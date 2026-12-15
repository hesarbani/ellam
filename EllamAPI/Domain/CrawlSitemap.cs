namespace Domain;

public sealed class CrawlSitemap
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public string Url { get; set; } = "";
    public string UrlHash { get; set; } = "";
    public int Offset { get; set; }
    public string? DocumentSha256 { get; set; }
    public bool Completed { get; set; }
    public bool OptionalProbe { get; set; }
}
