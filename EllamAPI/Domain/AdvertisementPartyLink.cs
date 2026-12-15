namespace Domain;

// Provenance of an explicitly classified advertisement. A link is not consent.
public sealed class AdvertisementPartyLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AdvertisementId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? OrganizationId { get; set; }
    public string EvidenceValue { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
