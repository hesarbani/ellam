namespace Domain;

public sealed class CrawlRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public int SourceRevision { get; set; }
    public int AccessRevision { get; set; }
    public Guid JobId { get; set; }
    public string Status { get; set; } = "Pending";
    public int MaxPages { get; set; }
    public int MaxDepth { get; set; }
    public int ProcessedPages { get; set; }
    public int FoundBusinesses { get; set; }
    public int FailedPages { get; set; }
    public string? StopReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastFetchedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class CrawlPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public string Url { get; set; } = "";
    public string UrlHash { get; set; } = "";
    public int Depth { get; set; }
    public bool Processed { get; set; }
    public Guid? SourceCategoryId { get; set; }
    public bool CategoryAmbiguous { get; set; }
}
