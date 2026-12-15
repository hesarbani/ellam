namespace Domain;

// A review event is an operational note, not proof of delivery or authority to retry.
public sealed class JobReviewEvent
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public QueuedJobStatus StatusAtReview { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
