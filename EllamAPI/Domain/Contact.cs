namespace Domain;

public sealed class Contact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? OrganizationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string BusinessPhone { get; set; } = string.Empty;
    public string Position { get; set; } = string.Empty;
    public bool DoNotContact { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
