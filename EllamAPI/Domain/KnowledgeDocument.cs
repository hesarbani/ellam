namespace Domain;

public sealed class KnowledgeDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public Guid? SourceFileId { get; set; }
    public string SourceFileName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public int Revision { get; set; } = 1;
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class KnowledgeDocumentVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public Guid? SourceFileId { get; set; }
    public string SourceFileName { get; set; } = "";
    public int Revision { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Status { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class KnowledgeDocumentChunk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public int Revision { get; set; }
    public int Position { get; set; }
    public string Content { get; set; } = "";
}
