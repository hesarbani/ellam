namespace Domain;

public sealed class ExtractedEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public string SourceUrl { get; set; } = "";
    public string SourceUrlHash { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string SourceEntityKey { get; set; } = "";
    public string SourceEntityKeyHash { get; set; } = "";
    public DateTimeOffset FirstObservedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastObservedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ExtractedFieldObservation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EntityId { get; set; }
    public string FieldName { get; set; } = "";
    public string ValueHash { get; set; } = "";
    public string RawValue { get; set; } = "";
    public string? NormalizedValue { get; set; }
    public string Evidence { get; set; } = "";
    public string Method { get; set; } = "";
    public decimal? Confidence { get; set; }
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;
    public string ReviewStatus { get; set; } = "Pending";
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public int Revision { get; set; } = 1;
}

public sealed class ExtractedFieldReviewEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ObservationId { get; set; }
    public int Revision { get; set; }
    public string Decision { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
