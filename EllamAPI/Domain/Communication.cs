namespace Domain;

public sealed class CommunicationChannel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "WebForm";
    public string Direction { get; set; } = "Inbound";
    public string Status { get; set; } = "Disconnected";
    public string Notes { get; set; } = string.Empty;
    public int DailyLimit { get; set; } = 100;
    public int IntervalSeconds { get; set; } = 2;
    public string? WorkStart { get; set; }
    public string? WorkEnd { get; set; }
    public string? AssignedTo { get; set; }
    public string? LastError { get; set; }
    public int Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CommunicationMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ChannelId { get; set; }
    public Guid? ContactId { get; set; }
    public string Direction { get; set; } = "Inbound";
    public string Status { get; set; } = "Unread";
    public string Subject { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Sender { get; set; } = string.Empty;
    public string? ExternalId { get; set; }
    public string? ThreadKey { get; set; }
    public Guid? ReplyToId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Revision { get; set; } = 1;
}

public sealed class CommunicationReceipt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public string Kind { get; set; } = "Manual";
    public string Status { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CommunicationChannelEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ChannelId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
