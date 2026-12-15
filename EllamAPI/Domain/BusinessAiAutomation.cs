namespace Domain;

public sealed class BusinessAiAutomationSetting
{
    public Guid SourceId { get; set; }
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public bool ExternalTransferAuthorized { get; set; }
    public int Revision { get; set; } = 1;
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BusinessAiAutomationEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public int Revision { get; set; }
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public bool ExternalTransferAuthorized { get; set; }
    public string ActorId { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

// Suggestions are pending evidence, never confirmed organization fields.
public sealed class BusinessAiSuggestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SourceId { get; set; }
    public Guid JobId { get; set; }
    public int PolicyRevision { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;
}
