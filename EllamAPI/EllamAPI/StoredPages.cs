using Application;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace EllamAPI;

public record StoredPage(PreviewObservation Observation, DateTimeOffset ObservedAt)
{
    public string Content => string.Join("\n", new[] {
        Observation.Title, Observation.BusinessName, Observation.Category, Observation.City,
        Observation.Address, Observation.Website, Observation.Email, string.Join(" ", Observation.Phones)
    }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

public interface IStoredPages
{
    Task<StructurePreviewObservation> Structure(Guid sourceId, string url, CancellationToken ct) => throw new NotSupportedException();
    Task<PreviewObservation> Profile(Guid sourceId, string url, bool allLinks, string rules, CancellationToken ct) => throw new NotSupportedException();
    Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct);
}

public sealed class StoredPages(EllamDbContext db, IConfiguration configuration, IWebHostEnvironment? environment = null) : IStoredPages
{
    private record Snapshot(PreviewObservation Observation, string? Compressed);
    private async Task<AiPreviewObservation> Extract(Guid sourceId, string url, bool structure, string? rules, bool all, CancellationToken ct)
    {
        var saved = await Read(sourceId, url, ct);
        if (saved.Observation.PublicSnapshot is not string encoded)
            throw new DiscoveryPreviewException("نمونهٔ ساختار صفحه در مخزن داخلی نیست.");
        using var buffer = new MemoryStream(Convert.FromBase64String(encoded));
        using var zip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Decompress);
        var bytes = new byte[900001];
        var length = await zip.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
        if (length == bytes.Length) throw new DiscoveryPreviewException("حجم صفحه بیش از حد مجاز است.");
        var agent = new PythonDiscoveryPreview(configuration["Agent:PythonExecutable"] ?? "py", Path.GetFullPath(Path.Combine(environment?.ContentRootPath ?? Directory.GetCurrentDirectory(), "..", "agents")));
        return await agent.ExtractStored(url, System.Text.Encoding.UTF8.GetString(bytes, 0, length), structure, rules, all, ct);
    }
    public async Task<StructurePreviewObservation> Structure(Guid sourceId, string url, CancellationToken ct)
    {
        var result = await Extract(sourceId, url, true, null, false, ct);
        using var data = JsonDocument.Parse(result.Content);
        return new(result.Observation, data.RootElement.GetProperty("html").GetString()!, data.RootElement.GetProperty("jsonld").GetString()!);
    }
    public async Task<PreviewObservation> Profile(Guid sourceId, string url, bool allLinks, string rules, CancellationToken ct)
        => (await Extract(sourceId, url, false, rules, allLinks, ct)).Observation;

    public static string? Serialize(PreviewObservation result)
    {
        var json = JsonSerializer.Serialize(new Snapshot(result with {
            ProfileCssValues = null, ProfileJsonDocuments = null, ProfileLinkValues = null,
            StructuredEntities = null, CategoryListingLinks = null, Links = result.Links?.Take(50).ToArray()
        }, result.PublicSnapshot));
        return json.Length <= 1400000 ? json : null;
    }

    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct)
    {
        var hash = BackgroundJobs.CrawlHandler.Hash(url);
        var page = await (from p in db.IndexedSourcePages.AsNoTracking()
            join run in db.CrawlRuns on p.LastRunId equals run.Id
            join source in db.DiscoverySources on p.SourceId equals source.Id
            where p.SourceId == sourceId && p.UrlHash == hash && run.SourceId == sourceId
                && source.Status == Domain.SourceReviewStatus.Approved && run.SourceRevision == source.Revision
                && run.AccessRevision == (db.SourceAccessSettings.Where(a => a.SourceId == sourceId)
                    .Select(a => (int?)a.Revision).FirstOrDefault() ?? 0)
                && !db.SourceAccessSettings.Any(a => a.SourceId == sourceId && a.Mode != "Public")
            select new { p.PublicObservationJson, p.LastObservedAt }).SingleOrDefaultAsync(ct);
        if (page?.PublicObservationJson is string json &&
            JsonSerializer.Deserialize<Snapshot>(json) is { } snapshot && snapshot.Observation.SourceUrl == url)
            return new(snapshot.Observation with { PublicSnapshot = snapshot.Compressed }, page.LastObservedAt);
        throw new DiscoveryPreviewException("نسخهٔ داخلی این صفحه موجود نیست. از بخش منابع، خزش صفحه را درخواست کنید.");
    }
}
