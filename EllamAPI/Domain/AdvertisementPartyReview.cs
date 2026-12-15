namespace Domain;

// Review is not consent or proof of identity. Evidence is intentionally not
// copied here: the advertisement remains the auditable source of provenance.
public sealed class AdvertisementPartyReview
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AdvertisementId { get; set; }
    public string Status { get; set; } = "Pending";
    public string Reason { get; set; } = "AMBIGUOUS_EVIDENCE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
