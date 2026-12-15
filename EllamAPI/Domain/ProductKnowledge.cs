namespace Domain;

// Each fact is independently reviewed; unreviewed suggestions must never be treated as confirmed.
public sealed class ProductKnowledge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Source { get; set; } = "User";
    public string Status { get; set; } = "Confirmed";
    public string SourceDetail { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Revision { get; set; } = 1;
}
