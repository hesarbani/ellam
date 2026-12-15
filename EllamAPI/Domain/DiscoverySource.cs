namespace Domain;

public enum SourceReviewStatus { Pending, Approved, Suspended }
public sealed class DiscoverySource
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? SourceHostKey { get; set; }
    public string Notes { get; set; } = string.Empty;
    public SourceReviewStatus Status { get; set; } = SourceReviewStatus.Pending;
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SourceReviewEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public int Revision { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
