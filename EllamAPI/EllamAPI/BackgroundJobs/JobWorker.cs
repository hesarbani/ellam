using Application;
using Microsoft.Data.SqlClient;

namespace EllamAPI.BackgroundJobs;

// A handler must classify uncertain external effects as UnknownOutcome.
public sealed record JobResult(JobFailure? Failure, string? ErrorCode = null, bool Yielded = false, int DeferredSeconds = 0)
{
    public static JobResult Success() => new((JobFailure?)null);
    public static JobResult Yield() => new(null, null, true);
    public static JobResult Defer(int seconds) => new(null, null, false, seconds);
}
public interface IJobHandler
{
    Task<JobResult> HandleAsync(JobLease lease, CancellationToken cancellationToken);
}

public sealed record JobHandlerRegistration(string Kind, Type HandlerType, bool ExpiredLeaseIsSafeToRetry, int MaxAttempts = 5, int LeaseSeconds = 60, int Concurrency = 1);

// There are deliberately no default handlers. Register only reviewed, explicit kinds.
public sealed class JobWorker(IServiceScopeFactory scopes, IEnumerable<JobHandlerRegistration> registrations, ILogger<JobWorker> logger, InfrastructureMonitor? monitor = null) : BackgroundService
{
    private readonly JobHandlerRegistration[] handlers = Validate(registrations);
    private static JobHandlerRegistration[] Validate(IEnumerable<JobHandlerRegistration> registrations)
    {
        var values = registrations.ToArray();
        if (values.Any(x => !JobKind.IsValid(x.Kind) || !typeof(IJobHandler).IsAssignableFrom(x.HandlerType) || !x.HandlerType.IsClass || x.HandlerType.IsAbstract || x.HandlerType.ContainsGenericParameters || x.MaxAttempts < 1 || x.LeaseSeconds is < 6 or > 3600 || x.Concurrency is < 1 or > 16) || values.Select(x => x.Kind).Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length)
            throw new InvalidOperationException("Invalid or duplicate job handler registration.");
        return values;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Each kind has its own loop so a slow handler cannot block unrelated work.
        await Task.WhenAll(handlers.SelectMany(x => Enumerable.Range(0, x.Concurrency).Select(_ => RunKindAsync(x, stoppingToken))));
    }

    private async Task RunKindAsync(JobHandlerRegistration registration, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var found = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
                // Resolve the handler before leasing work. A missing dependency is a
                // deployment error and must not consume attempts or strand jobs in
                // NeedsReview when no handler ever had a chance to execute.
                var handler = (IJobHandler)scope.ServiceProvider.GetRequiredService(registration.HandlerType);
                var lease = await queue.ClaimAsync(registration.Kind, TimeSpan.FromSeconds(registration.LeaseSeconds), registration.ExpiredLeaseIsSafeToRetry, registration.MaxAttempts, stoppingToken);
                monitor?.Pulse(registration.Kind);
                if (lease is not null)
                {
                    found = true;
                    await ProcessAsync(queue, handler, registration, lease, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Avoid logging exception messages, payloads or provider responses.
                logger.LogError("Queue loop failed for {Kind}: {ExceptionType}", registration.Kind, ex.GetType().Name);
                // A claim may already have succeeded before handler resolution or
                // result persistence failed. Back off in that case too, rather than
                // rapidly claiming more jobs while the underlying fault persists.
                found = false;
            }
            if (!found) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessAsync(IJobQueue queue, IJobHandler handler, JobHandlerRegistration registration, JobLease lease, CancellationToken stoppingToken)
    {
        using var processing = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var heartbeat = HeartbeatAsync(registration, lease, processing);
        JobResult? result = null;
        var interrupted = false;
        var heartbeatOk = false;
        try { result = await handler.HandleAsync(lease, processing.Token); }
        catch (OperationCanceledException) when (processing.IsCancellationRequested) { }
        catch (Exception ex) when (registration.Kind == CrawlHandler.Kind && IsSqlDeadlock(ex))
        {
            // SQL Server rolls back the deadlock victim's transaction. Crawl
            // checkpoints are lease-fenced and can be replayed safely.
            logger.LogWarning("SQL deadlock during crawl; retrying the checkpoint");
            result = new JobResult(JobFailure.Retryable, "SQL_DEADLOCK");
        }
        catch (Exception ex) when (registration.Kind == CrawlHandler.Kind && HasSqlError(ex, 51071))
        {
            // The crawl checkpoint transaction has rolled back before the
            // application-lock timeout escapes the handler.
            logger.LogWarning("Crawl checkpoint lock unavailable; retrying");
            result = new JobResult(JobFailure.Retryable, "CRAWL_CHECKPOINT_LOCK");
        }
        catch (Exception ex)
        {
            logger.LogError("Job handler failed for {Kind}: {ExceptionType}", registration.Kind, ex.GetType().Name);
            result = new JobResult(JobFailure.UnknownOutcome, "HANDLER_EXCEPTION");
        }
        finally { interrupted = processing.IsCancellationRequested; await processing.CancelAsync(); heartbeatOk = await heartbeat; }

        // A lost lease or shutdown makes the outcome uncertain; let expiry policy
        // decide recovery instead of recording an unfenced result.
        if (interrupted || !heartbeatOk || stoppingToken.IsCancellationRequested) return;
        // An invalid handler result must never fall through to lease-expiry retry:
        // the handler may already have caused an external effect. Do not retain its
        // malformed error text, which can contain provider responses or PII.
        if (result is null || !IsValidResult(result) || (result.Yielded && (registration.Kind != CrawlHandler.Kind || !registration.ExpiredLeaseIsSafeToRetry)) || (result.DeferredSeconds > 0 && (!registration.ExpiredLeaseIsSafeToRetry || registration.Kind is not ("divar-discovery" or "divar-advertisement"))))
        {
            logger.LogError("Invalid job handler result for {Kind}", registration.Kind);
            result = new JobResult(JobFailure.UnknownOutcome, "INVALID_HANDLER_RESULT");
        }
        var applied = result.DeferredSeconds > 0
            ? await queue.DeferAsync(lease, TimeSpan.FromSeconds(result.DeferredSeconds), stoppingToken)
            : result.Yielded
            ? await queue.YieldAsync(lease, stoppingToken)
            : result.Failure is null
            ? await queue.CompleteAsync(lease, stoppingToken)
            : await queue.FailAsync(lease, result.Failure.Value, result.ErrorCode ?? "HANDLER_FAILURE", registration.MaxAttempts, stoppingToken);
        if (!applied) logger.LogWarning("Job result was fenced for {Kind}", registration.Kind);
    }

    public static bool IsSqlDeadlock(Exception exception)
    {
        return HasSqlError(exception, 1205);
    }

    private static bool HasSqlError(Exception exception, int number)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException sql && sql.Number == number) return true;
        return false;
    }

    private static bool IsValidResult(JobResult result) =>
        result.Failure is null
            ? result.ErrorCode is null && result.DeferredSeconds is >= 0 and <= 86400 && !(result.Yielded && result.DeferredSeconds != 0)
            : !result.Yielded && result.DeferredSeconds == 0 && Enum.IsDefined(result.Failure.Value) && (result.ErrorCode is null ||
                (result.ErrorCode.Length is > 0 and <= 100 && result.ErrorCode.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')));

    private async Task<bool> HeartbeatAsync(JobHandlerRegistration registration, JobLease lease, CancellationTokenSource processing)
    {
        try
        {
            while (!processing.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(registration.LeaseSeconds / 3), processing.Token);
                await using var scope = scopes.CreateAsyncScope();
                if (!await scope.ServiceProvider.GetRequiredService<IJobQueue>().RenewAsync(lease, TimeSpan.FromSeconds(registration.LeaseSeconds), processing.Token))
                {
                    logger.LogWarning("Job lease lost for {Kind}", registration.Kind);
                    await processing.CancelAsync();
                    return false;
                }
                monitor?.Pulse(registration.Kind);
            }
        }
        catch (OperationCanceledException) when (processing.IsCancellationRequested) { return true; }
        catch (Exception ex)
        {
            logger.LogError("Job heartbeat failed for {Kind}: {ExceptionType}", registration.Kind, ex.GetType().Name);
            await processing.CancelAsync();
            return false;
        }
        return true;
    }
}
