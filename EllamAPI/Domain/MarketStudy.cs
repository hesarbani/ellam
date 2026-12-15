namespace Domain;

public sealed class MarketStudy
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public Guid? ProductId { get; set; }
    public string Question { get; set; } = string.Empty;
    public string Findings { get; set; } = string.Empty;
    public string EvidenceUrls { get; set; } = string.Empty;
    public string Status { get; set; } = "Draft";
    public int Revision { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
