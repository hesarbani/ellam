namespace Domain;

// An advertisement is evidence from a source, not automatically a business or consent.
public sealed class SourceAdvertisement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public string ExternalId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public Guid? SourceCategoryId { get; set; }
    public string CategoryPathJson { get; set; } = "[]";
    public DateTimeOffset ObservedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<SourceAdvertisementPhone> Phones { get; set; } = new List<SourceAdvertisementPhone>();
}

public sealed class SourceAdvertisementPhone
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AdvertisementId { get; set; }
    public string Number { get; set; } = "";
}
