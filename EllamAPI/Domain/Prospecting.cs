namespace Domain;

// A saved recipe has no result. Each execution is an immutable snapshot.
public sealed class ProspectRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string SettingsJson { get; set; } = "";
    public string? ResultJson { get; set; }
    public string ContactIdsJson { get; set; } = "[]";
    public Guid? CampaignId { get; set; }
    public bool Archived { get; set; }
    public string ActorId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
