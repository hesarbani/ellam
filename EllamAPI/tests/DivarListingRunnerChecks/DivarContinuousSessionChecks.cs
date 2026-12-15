using System.Text.Json;
using EllamAPI.BackgroundJobs;

internal static class DivarContinuousSessionChecks
{
    private const string Listing = "https://divar.ir/s/tehran";
    public static async Task RunAsync()
    {
        var source = Guid.NewGuid();
        var unauthorizedStarts = 0;
        await using (var unauthorized = new DivarContinuousSession((_, _) => { unauthorizedStarts++; return Task.FromResult<IDivarContinuousTransport>(new BlockingTransport(block: false)); }))
        {
            try { await unauthorized.ObserveListing(source, Listing, default, _ => Task.FromResult(false)); throw new Exception("Revoked listing accepted"); }
            catch (DivarObservationRevoked) { }
            try { await unauthorized.ObserveAdvertisement(source, Listing, "https://divar.ir/v/a/id", default, authorize: _ => Task.FromResult(false)); throw new Exception("Revoked ad accepted"); }
            catch (DivarObservationRevoked) { }
            if (unauthorizedStarts != 0) throw new Exception("Revoked job started a browser");
        }
        var transport = new BlockingTransport();
        var starts = 0;
        await using var session = new DivarContinuousSession((_, _) => { starts++; return Task.FromResult<IDivarContinuousTransport>(transport); });
        var first = session.ObserveListing(source, Listing, default);
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = session.ObserveListing(source, Listing, default);
        if (transport.Calls != 1) throw new Exception("Concurrent operations escaped the session lock");
        transport.Proceed.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        await session.ReleaseAsync(source, default);
        if (transport.MaxConcurrent != 1 || starts != 1 || !transport.Disposed) throw new Exception("Session did not serialize or release its browser");

        var waitingTransport = new BlockingTransport();
        await using (var waitingSession = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(waitingTransport)))
        {
            var allowed = true;
            var active = waitingSession.ObserveListing(source, Listing, default);
            await waitingTransport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var queued = waitingSession.ObserveListing(source, Listing, default, _ => Task.FromResult(allowed));
            allowed = false;
            waitingTransport.Proceed.TrySetResult();
            await active;
            try { await queued; throw new Exception("Revoked waiting operation accepted"); }
            catch (DivarObservationRevoked) { }
            if (waitingTransport.Calls != 1) throw new Exception("Revoked waiting operation navigated");
        }

        var broken = new BrokenTransport();
        var replacement = new BlockingTransport(block: false);
        var attempts = 0;
        await using var recovering = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(++attempts == 1 ? broken : replacement));
        var (_, error) = await recovering.ObserveListing(source, Listing, default);
        if (error != "LISTING_BROWSER_FAILED" || !broken.Disposed) throw new Exception("Broken browser was not disposed");
        var (result, recoveredError) = await recovering.ObserveListing(source, Listing, default);
        if (result is null || recoveredError is not null || attempts != 2) throw new Exception("Browser did not recover after process failure");

        var cancelled = new BlockingTransport();
        await using var cancelSession = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(cancelled));
        using var cts = new CancellationTokenSource();
        var running = cancelSession.ObserveListing(source, Listing, cts.Token);
        await cancelled.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        try { await running; throw new Exception("Cancelled operation completed"); }
        catch (OperationCanceledException) { }
        if (!cancelled.Disposed) throw new Exception("Cancelled browser was not released");
    }

    private sealed class BlockingTransport(bool block = true) : IDivarContinuousTransport
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls, MaxConcurrent;
        private int current;
        public bool Disposed;
        public async Task<JsonDocument> ExecuteAsync(string operation, string? url, bool revealContact, CancellationToken ct)
        {
            Calls++;
            var concurrent = Interlocked.Increment(ref current);
            MaxConcurrent = Math.Max(MaxConcurrent, concurrent);
            try
            {
                Entered.TrySetResult();
                if (block) await Proceed.Task.WaitAsync(ct);
                return JsonDocument.Parse("""{"status":"completed","coverage":"visible_only","may_be_truncated":false,"links":{"advertisements":["https://divar.ir/v/a/id"],"listings":[]}}""");
            }
            finally { Interlocked.Decrement(ref current); }
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private sealed class BrokenTransport : IDivarContinuousTransport
    {
        public bool Disposed;
        public Task<JsonDocument> ExecuteAsync(string operation, string? url, bool revealContact, CancellationToken ct) => throw new EndOfStreamException();
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
