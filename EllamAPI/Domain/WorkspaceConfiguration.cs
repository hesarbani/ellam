namespace Domain;

/// <summary>Single-workspace operational settings. Secrets are stored by dedicated protected stores, never here.</summary>
public sealed class WorkspaceConfiguration
{
    public int Id { get; set; } = 1;
    public string Name { get; set; } = "اعلام";
    public string TimeZoneId { get; set; } = "Asia/Tehran";
    public string CurrencyCode { get; set; } = "IRR";
    public decimal? MaxCampaignBudget { get; set; }
    public int MaxSandboxRecipients { get; set; } = 100;
    public bool SandboxCampaignsEnabled { get; set; } = true;
    public int Revision { get; set; } = 1;
    public string UpdatedBy { get; set; } = "system";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
