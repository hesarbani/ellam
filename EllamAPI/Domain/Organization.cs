namespace Domain;

public sealed class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public Guid? CategoryId { get; set; }
    // Non-null only while this category was assigned automatically from a
    // source listing. Manual edits clear it so later crawl conflicts cannot
    // undo an operator's decision.
    public Guid? AutoCategorySourceId { get; set; }
    public Guid? SourceId { get; set; }
    public DateTimeOffset? SourceObservedAt { get; set; }
    public string? PartyType { get; set; }
    public string? Website { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? ImageUrl { get; set; }
    public string? Description { get; set; }
    public string City { get; set; } = string.Empty;
    public string? Province { get; set; }
    public string BusinessPhone { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public int Revision { get; set; } = 1;
    public Guid? MergedIntoOrganizationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
