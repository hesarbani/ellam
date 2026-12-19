namespace Application;
public sealed record PreviewLink(string Title, string Url);
public sealed record PreviewCategorySegment(string Name, string? Url);
public sealed record PreviewCategoryListingLink(string Url);
public sealed record PreviewStructuredEntity(string EntityType, string SourceEntityKey, ExtractedFieldInput[] Fields);
public sealed record PhoneEvidence(string Phone, string Kind);
public sealed record CategoryEvidence(string Name, string Kind);
public sealed record PreviewObservation(string SourceUrl, string Title, string[] Phones, string? Category, string ContactPermission, string StoragePermission, PreviewLink[]? Links = null, string? BusinessName = null, string? Address = null, string? Website = null, string? Email = null, string? ImageUrl = null, double? Latitude = null, double? Longitude = null, PreviewCategorySegment[][]? CategoryPaths = null, bool IsBusinessDetail = false, string? City = null, PreviewCategoryListingLink[]? CategoryListingLinks = null, PreviewStructuredEntity[]? StructuredEntities = null, int? HttpStatus = null, string? ContentType = null, Dictionary<string, string[]>? ProfileCssValues = null, string[]? ProfileJsonDocuments = null, string? Province = null, string? BusinessIdentityUrl = null, Dictionary<string, PreviewLink[]>? ProfileLinkValues = null, string[]? ImageUrls = null, PhoneEvidence[]? PhoneEvidence = null, CategoryEvidence[]? CategoryEvidence = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PublicSnapshot { get; init; }
}
public sealed class DiscoveryPreviewException(string message, int? httpStatus = null, string? failureCode = null) : Exception(message)
{
    public int? HttpStatus { get; } = httpStatus;
    public string? FailureCode { get; } = failureCode;
}
public sealed record AiPreviewObservation(PreviewObservation Observation, string Content);
public sealed record StructurePreviewObservation(PreviewObservation Observation, string HtmlSample, string JsonLdSample);
public sealed record SitemapBatch(string Kind, string[] Urls, string Sha256, int? NextOffset);
public interface IDiscoveryPreview {
    Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct);
    Task<PreviewObservation> FetchForCrawl(string url, string allowedHost, CancellationToken ct) => Fetch(url, allowedHost, ct);
    Task<PreviewObservation> FetchForProfile(string url, string allowedHost, bool allLinks, string rulesJson, CancellationToken ct) => allLinks ? FetchForCrawl(url, allowedHost, ct) : Fetch(url, allowedHost, ct);
    // Implementations must explicitly opt in; never fall back to an anonymous request.
    Task<PreviewObservation> FetchForAuthenticatedCrawl(string url, string allowedHost, bool allLinks, string bearerToken, string? rulesJson, CancellationToken ct) => throw new NotSupportedException("Authenticated source fetching is not supported by this preview provider.");
    Task<SitemapBatch> FetchSitemapBatch(string url, string allowedHost, int offset, string? expectedSha256, int batchSize, int maxDocumentBytes, CancellationToken ct) => throw new NotSupportedException();
    Task<AiPreviewObservation> FetchForAi(string url, string allowedHost, CancellationToken ct) => throw new NotSupportedException();
    Task<StructurePreviewObservation> FetchForStructure(string url, string allowedHost, CancellationToken ct) => throw new NotSupportedException();
}
