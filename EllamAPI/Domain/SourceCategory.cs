namespace Domain;

public sealed class SourceCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public Guid? ParentId { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = "";
    public string? CategoryUrl { get; set; }
    public string EvidenceUrl { get; set; } = "";
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;
}
