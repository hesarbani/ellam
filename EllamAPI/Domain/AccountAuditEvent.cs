namespace Domain;

public sealed class AccountAuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TargetUserId { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
