namespace Domain;

public sealed class CrawlDomainThrottle
{
    public string Host { get; set; } = "";
    public DateTimeOffset NextAllowedAt { get; set; }
}
