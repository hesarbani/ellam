namespace Domain;
public sealed class SiteStructurePolicy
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
public sealed class SiteStructureProposal
{
    public Guid JobId { get; set; }
    public Guid SourceId { get; set; }
    public Guid ProfileId { get; set; }
    public string SourceUrl { get; set; } = "";
    public int PolicyRevision { get; set; }
    public string EvidenceJson { get; set; } = "";
    public string SampleHash { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    // Null represents proposals created before validation results were recorded.
    public string? PageType { get; set; }
    public string? ValidationCode { get; set; }
    public int? ValidationSampleCount { get; set; }
    public int? ValidationConfirmedCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
