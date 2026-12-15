using Application;
using EllamAPI.BackgroundJobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

await Check("success", typeof(SuccessHandler), "complete", false);
await Check("exception", typeof(ExceptionHandler), "UNKNOWNOUTCOME:HANDLER_EXCEPTION", false);
await Check("retry", typeof(RetryHandler), "RETRYABLE:TRANSIENT", false);
await Check("invalid-code", typeof(InvalidCodeHandler), "UNKNOWNOUTCOME:INVALID_HANDLER_RESULT", false);
await Check("invalid-kind", typeof(InvalidKindHandler), "UNKNOWNOUTCOME:INVALID_HANDLER_RESULT", false);
await Check("invalid-success", typeof(InvalidSuccessHandler), "UNKNOWNOUTCOME:INVALID_HANDLER_RESULT", false);
await Check("null-result", typeof(NullHandler), "UNKNOWNOUTCOME:INVALID_HANDLER_RESULT", false);
await CheckYield();
await Check("lost", typeof(WaitHandler), "cancelled", true);
await CheckShutdown();
await CheckHandlerResolutionBackoff();
await CheckConcurrentWorkers();
CheckInvalidRegistrations();
Console.WriteLine("Worker checks passed: completion, unknown exception, heartbeat, shutdown and loop backoff.");

static void CheckInvalidRegistrations()
{
    using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
    var invalid = new[]
    {
        new JobHandlerRegistration("delivery ", typeof(SuccessHandler), false),
        new JobHandlerRegistration(" delivery", typeof(SuccessHandler), false),
        new JobHandlerRegistration("deliv\u00e9ry", typeof(SuccessHandler), false),
        new JobHandlerRegistration("delivery\t", typeof(SuccessHandler), false),
        new JobHandlerRegistration("abstract-handler", typeof(AbstractHandler), false),
        new JobHandlerRegistration("open-generic", typeof(GenericHandler<>), false),
        new JobHandlerRegistration("interface-handler", typeof(IJobHandler), false),
    };
    foreach (var registration in invalid)
    {
        try
        {
            _ = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(),
                [registration], services.GetRequiredService<ILogger<JobWorker>>());
            throw new Exception("Invalid job handler registration accepted: " + registration.Kind);
        }
        catch (InvalidOperationException ex) when (ex.Message == "Invalid or duplicate job handler registration.") { }
    }
}

static async Task CheckYield()
{
    var queue = new FakeQueue(CrawlHandler.Kind, false);
    await using var services = new ServiceCollection().AddLogging().AddSingleton<IJobQueue>(queue).AddScoped<YieldHandler>()
        .AddSingleton(new JobHandlerRegistration(CrawlHandler.Kind, typeof(YieldHandler), true, 3, 6)).BuildServiceProvider();
    var worker = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(), services.GetServices<JobHandlerRegistration>(), services.GetRequiredService<ILogger<JobWorker>>());
    await worker.StartAsync(default);
    var actual = await queue.Result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    if (actual != "yield" || queue.Completions != 0) throw new Exception("Checkpoint result was not yielded");
}

static async Task Check(string kind, Type handlerType, string expected, bool loseLease)
{
    var queue = new FakeQueue(kind, loseLease);
    var services = new ServiceCollection().AddLogging().AddSingleton<IJobQueue>(queue).AddScoped(handlerType)
        .AddSingleton(new JobHandlerRegistration(kind, handlerType, false, 3, 6)).BuildServiceProvider();
    await using var disposable = services;
    var worker = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(), services.GetServices<JobHandlerRegistration>(), services.GetRequiredService<ILogger<JobWorker>>());
    await worker.StartAsync(default);
    var actual = await queue.Result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    if (actual != expected) throw new Exception($"Expected {expected}, received {actual}");
    if (loseLease && queue.Renewals == 0) throw new Exception("Heartbeat was not attempted");
    if (loseLease && queue.Completions != 0) throw new Exception("Lost lease was completed");
}
static async Task CheckShutdown()
{
    var queue = new FakeQueue("shutdown", false);
    await using var services = new ServiceCollection().AddLogging().AddSingleton<IJobQueue>(queue).AddScoped<WaitHandler>()
        .AddSingleton(new JobHandlerRegistration("shutdown", typeof(WaitHandler), false, 3, 6)).BuildServiceProvider();
    var worker = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(), services.GetServices<JobHandlerRegistration>(), services.GetRequiredService<ILogger<JobWorker>>());
    await worker.StartAsync(default);
    await queue.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    if (queue.Completions != 0 || queue.Result.Task.IsCompleted) throw new Exception("Shutdown recorded an uncertain outcome");
}

static async Task CheckHandlerResolutionBackoff()
{
    var queue = new FakeQueue("missing-handler", false, repeatClaims: true);
    // Deliberately omit the handler registration to simulate a deployment error.
    await using var services = new ServiceCollection().AddLogging().AddSingleton<IJobQueue>(queue)
        .AddSingleton(new JobHandlerRegistration("missing-handler", typeof(SuccessHandler), false, 3, 6)).BuildServiceProvider();
    var logger = new ErrorCapturingLogger();
    var worker = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(), services.GetServices<JobHandlerRegistration>(), logger);
    await worker.StartAsync(default);
    await logger.Error.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await Task.Delay(500);
    await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    if (queue.Claims != 0) throw new Exception($"Handler resolution failure leased {queue.Claims} jobs");
    if (logger.Errors != 1) throw new Exception($"Handler resolution failure logged {logger.Errors} errors without backoff");
}

static async Task CheckConcurrentWorkers()
{
    var queue = new FakeQueue("parallel-crawl", false, repeatClaims: true);
    var tracker = new ParallelTracker();
    await using var services = new ServiceCollection().AddLogging().AddSingleton<IJobQueue>(queue)
        .AddSingleton(tracker).AddScoped<ParallelHandler>()
        .AddSingleton(new JobHandlerRegistration("parallel-crawl", typeof(ParallelHandler), true, 3, 60, 3)).BuildServiceProvider();
    var worker = new JobWorker(services.GetRequiredService<IServiceScopeFactory>(), services.GetServices<JobHandlerRegistration>(), services.GetRequiredService<ILogger<JobWorker>>());
    await worker.StartAsync(default);
    await tracker.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await worker.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
    if (tracker.Started != 3 || queue.Completions != 0) throw new Exception("Concurrent work or shutdown fencing failed");
}

sealed class ParallelTracker
{
    public int Started;
    public TaskCompletionSource AllStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
sealed class ParallelHandler(ParallelTracker tracker) : IJobHandler
{
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken token)
    {
        if (Interlocked.Increment(ref tracker.Started) == 3) tracker.AllStarted.TrySetResult();
        try { await Task.Delay(Timeout.Infinite, token); } catch (OperationCanceledException) { }
        return JobResult.Success();
    }
}

sealed class ErrorCapturingLogger : ILogger<JobWorker>
{
    public int Errors;
    public TaskCompletionSource Error { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (level != LogLevel.Error) return;
        Interlocked.Increment(ref Errors);
        Error.TrySetResult();
    }
}

sealed class SuccessHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(JobResult.Success()); }
abstract class AbstractHandler : IJobHandler { public abstract Task<JobResult> HandleAsync(JobLease lease, CancellationToken token); }
sealed class GenericHandler<T> : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(JobResult.Success()); }
sealed class YieldHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(JobResult.Yield()); }
sealed class ExceptionHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => throw new InvalidOperationException("private data"); }
sealed class RetryHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(new JobResult(JobFailure.Retryable, "TRANSIENT")); }
sealed class InvalidCodeHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(new JobResult(JobFailure.Retryable, "private provider response")); }
sealed class InvalidKindHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(new JobResult((JobFailure)999, "ERROR")); }
sealed class InvalidSuccessHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult(new JobResult(null, "ERROR")); }
sealed class NullHandler : IJobHandler { public Task<JobResult> HandleAsync(JobLease lease, CancellationToken token) => Task.FromResult<JobResult>(null!); }
sealed class WaitHandler : IJobHandler
{
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken token)
    {
        try { await Task.Delay(Timeout.Infinite, token); }
        catch (OperationCanceledException) { }
        return JobResult.Success();
    }
}
sealed class FakeQueue(string expectedKind, bool loseLease, bool repeatClaims = false) : IJobQueue
{
    private int claimed;
    public int Claims;
    public int Renewals;
    public int Completions;
    public TaskCompletionSource<string> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<Guid> EnqueueAsync(string kind, string key, string payload, DateTimeOffset availableAt, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<JobLease?> ClaimAsync(string kind, TimeSpan duration, bool safe, int maxAttempts = 5, CancellationToken ct = default)
    {
        if (kind != expectedKind) throw new Exception("Wrong job kind");
        Interlocked.Increment(ref Claims);
        if (!repeatClaims && Interlocked.Exchange(ref claimed, 1) != 0) return Task.FromResult<JobLease?>(null);
        Started.TrySetResult();
        return Task.FromResult<JobLease?>(new JobLease(Guid.NewGuid(), Guid.NewGuid(), kind, "key", "{}", 1, DateTimeOffset.UtcNow.Add(duration)));
    }
    public Task<bool> RenewAsync(JobLease lease, TimeSpan duration, CancellationToken ct = default)
    {
        Interlocked.Increment(ref Renewals);
        if (loseLease) Result.TrySetResult("cancelled");
        return Task.FromResult(!loseLease);
    }
    public Task<bool> CompleteAsync(JobLease lease, CancellationToken ct = default) { Interlocked.Increment(ref Completions); Result.TrySetResult("complete"); return Task.FromResult(true); }
    public Task<bool> YieldAsync(JobLease lease, CancellationToken ct = default) { Result.TrySetResult("yield"); return Task.FromResult(true); }
    public Task<bool> DeferAsync(JobLease lease, TimeSpan delay, CancellationToken ct = default) { Result.TrySetResult("defer"); return Task.FromResult(true); }
    public Task<bool> FailAsync(JobLease lease, JobFailure failure, string code, int maxAttempts, CancellationToken ct = default) { Result.TrySetResult($"{failure.ToString().ToUpperInvariant()}:{code}"); return Task.FromResult(true); }
}
