namespace Domain;

public enum PermissionChannel { Sms, Email }
public enum PermissionDecision { Granted, Revoked }

// Append-only evidence; possession of contact details is never consent.
public sealed class ContactPermission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContactId { get; set; }
    public PermissionChannel Channel { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public PermissionDecision Decision { get; set; }
    public string Evidence { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.UtcNow;
}
