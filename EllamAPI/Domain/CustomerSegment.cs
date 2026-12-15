namespace Domain;

public sealed class CustomerSegment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Guid? ProductId { get; set; }
    public Guid? CategoryId { get; set; }
    public string CategoryIdsJson { get; set; } = "[]";
    public string Province { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string ProvincesJson { get; set; } = "[]";
    public string CitiesJson { get; set; } = "[]";
    public string PartyType { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public int Revision { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
