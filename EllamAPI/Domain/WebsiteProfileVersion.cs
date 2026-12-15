namespace Domain;

// Immutable proposal content; approving an old version is an explicit rollback.
public sealed class WebsiteProfileVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public int SourceRevision { get; set; }
    public int Version { get; set; }
    public string ScopeKey { get; set; } = "legacy";
    public string RulesJson { get; set; } = "";
    public bool IsActive { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
}
