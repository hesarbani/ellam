namespace Domain;

// A lease is an ownership claim, not proof that an external side effect happened.
public enum QueuedJobStatus { Pending, Leased, Completed, DeadLetter, NeedsReview, Paused, Cancelled }

public sealed class QueuedJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public QueuedJobStatus Status { get; set; } = QueuedJobStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public Guid? LeaseToken { get; set; }
    // Capture the policy at claim time; future deployments may change it.
    public bool LeaseSafeToRetry { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string? LastErrorCode { get; set; }
}
