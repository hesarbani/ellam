namespace Domain;

public sealed class OrganizationPhone
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = "";
    public Guid SourceId { get; set; }
    public string SourceUrl { get; set; } = "";
    public DateTimeOffset FirstObservedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastObservedAt { get; set; } = DateTimeOffset.UtcNow;
}
