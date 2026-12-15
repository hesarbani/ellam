namespace Domain;

public sealed class CrawlSchedule
{
    public Guid SourceId { get; set; }
    public bool Enabled { get; set; }
    public bool ContinuousEnabled { get; set; }
    public string ListingUrl { get; set; } = "";
    public string? TargetUrlsJson { get; set; }
    public int TargetCursor { get; set; }
    public int IntervalSeconds { get; set; } = 60;
    public int ProcessingPerMinute { get; set; } = 1;
    public int Revision { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastErrorCode { get; set; }
}

public sealed class CrawlAdvertisementIndex
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public string ExternalId { get; set; } = "";
    public string Url { get; set; } = "";
    public string? ListingUrl { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? JobId { get; set; }
    public int SourceRevision { get; set; }
    public int AccessRevision { get; set; }
    public string? LastErrorCode { get; set; }
}
