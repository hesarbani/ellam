namespace Domain;

// Latest successfully observed page metadata, independent of the per-run frontier.
public sealed class IndexedSourcePage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public Guid LastRunId { get; set; }
    public string Url { get; set; } = "";
    public string UrlHash { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PublicObservationJson { get; set; }
    public string? Title { get; set; }
    public string? PageType { get; set; }
    public int? HttpStatus { get; set; }
    public string? ContentType { get; set; }
    public DateTimeOffset FirstObservedAt { get; set; }
    public DateTimeOffset LastObservedAt { get; set; }
}
