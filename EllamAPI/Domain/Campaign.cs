namespace Domain;

public enum CampaignStatus { Draft, Review, Approved, Scheduled, Running, Paused, Completed, Cancelled, Failed }
public sealed class Campaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public Guid? AudienceSegmentId { get; set; }
    public string Goal { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty;
    public PermissionChannel? DeliveryChannel { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public Guid? ProductId { get; set; }
    public DateTimeOffset? ProductUpdatedAt { get; set; }
    public string MessageContent { get; set; } = string.Empty;
    public string ProviderMode { get; set; } = "sandbox";
    public bool DeliveryAuthorized { get; set; }
    public decimal? Budget { get; set; }
    public DateOnly? StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CampaignRecipient
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }
    public int CampaignRevision { get; set; }
    public Guid ContactId { get; set; }
    public string ChannelAddress { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Status { get; set; } = "Queued";
    public string? ProviderReference { get; set; }
    public string? ErrorCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SubmittedAt { get; set; }
}

public sealed class CampaignRecipientEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RecipientId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string ActorId { get; set; } = "system";
    public string? ProviderReference { get; set; }
    public string? ErrorCode { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CampaignEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }
    public int Revision { get; set; }
    public string Action { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    // Null for legacy events and events that do not submit a draft for review.
    public string? SnapshotJson { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
