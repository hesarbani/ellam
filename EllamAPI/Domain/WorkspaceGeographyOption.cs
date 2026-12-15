namespace Domain;

public sealed class WorkspaceGeographyOption
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Province { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
