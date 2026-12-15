namespace Application;

// Keep job kinds unambiguous across .NET and SQL Server string comparison.
// In particular, SQL Server ignores trailing spaces in equality comparisons.
public static class JobKind
{
    public static bool IsValid(string? kind) => kind is { Length: > 0 and <= 100 } &&
        kind.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.');
}

// A lease fences database updates; it cannot make an external side effect exactly-once.
public sealed record JobLease(Guid Id, Guid Token, string Kind, string IdempotencyKey, string Payload, int Attempts, DateTimeOffset ExpiresAt);
public enum JobFailure { Retryable, Permanent, UnknownOutcome }
public interface IJobQueue
{
    Task<Guid> EnqueueAsync(string kind, string key, string payload, DateTimeOffset availableAt, CancellationToken ct = default);
    Task<JobLease?> ClaimAsync(string kind, TimeSpan leaseDuration, bool expiredLeaseIsSafeToRetry, int maxAttempts = 5, CancellationToken ct = default);
    Task<bool> RenewAsync(JobLease lease, TimeSpan leaseDuration, CancellationToken ct = default);
    Task<bool> CompleteAsync(JobLease lease, CancellationToken ct = default);
    // Return a checkpointed, idempotent job to the end of the eligible queue.
    Task<bool> YieldAsync(JobLease lease, CancellationToken ct = default);
    // Defer a fenced, replay-safe job without holding a worker or consuming a retry.
    Task<bool> DeferAsync(JobLease lease, TimeSpan delay, CancellationToken ct = default);
    Task<bool> FailAsync(JobLease lease, JobFailure failure, string errorCode, int maxAttempts, CancellationToken ct = default);
}
