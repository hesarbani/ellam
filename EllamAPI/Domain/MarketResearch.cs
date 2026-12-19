namespace Domain;

public sealed class ResearchReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StudyId { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Data { get; set; } = "";
}

public sealed class ResearchRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StudyId { get; set; }
    public int Revision { get; set; }
    public Guid SourceId { get; set; }
    public Guid? RunId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Filters { get; set; } = "";
    public string ActorId { get; set; } = "";
}
