using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EllamAPI;

// Only vectors are cached. Authorisation and active document revisions come from SQL on every request.
public sealed class LocalEmbeddings : IDisposable
{
    readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 4096 });
    readonly SemaphoreSlim gate = new(1, 1);
    readonly HttpClient client = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    }) { MaxResponseContentBufferSize = 4 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(115) };
    public void Dispose() { client.Dispose(); cache.Dispose(); gate.Dispose(); }

    public async Task<float[][]> Encode(AiConnectionSettings settings, string[] texts, CancellationToken ct)
    {
        if (settings.Provider != "Ollama" || string.IsNullOrEmpty(settings.EmbeddingModel) ||
            !Uri.TryCreate(settings.LocalAddress, UriKind.Absolute, out var host) || !host.IsLoopback ||
            host.Scheme != "http" || settings.EmbeddingModel.Contains("cloud", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Local embeddings unavailable");
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(5), ct)) throw new TimeoutException();
        try
        {
            var vectors = new float[texts.Length][];
            var pending = new List<(int Index,string Key)>();
            for (int i=0; i<texts.Length; i++)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texts[i])));
                var key = $"{host}|{settings.EmbeddingModel}|{hash}";
                if (i > 0 && cache.TryGetValue<float[]>(key, out var hit) && hit != null) vectors[i] = hit;
                else pending.Add((i,key));
            }
            foreach (var batch in pending.Chunk(8))
            {
                using var response = await client.PostAsJsonAsync(new Uri(host, "/api/embed"), new {
                    model = settings.EmbeddingModel, input = batch.Select(x => texts[x.Index]).ToArray(),
                    truncate = false, keep_alive = "5m"
                }, ct);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<EmbeddingResult>(ct);
                if (result?.Embeddings == null || result.Embeddings.Length != batch.Length) throw new InvalidDataException();
                for (int j=0; j<batch.Length; j++)
                {
                    var vector = result.Embeddings[j];
                    if (vector is not { Length: >= 8 and <= 8192 } || vector.Any(x => !float.IsFinite(x))) throw new InvalidDataException();
                    var length = Math.Sqrt(vector.Sum(x => (double)x*x));
                    if (length < 1e-10) throw new InvalidDataException();
                    for (int k=0;k<vector.Length;k++) vector[k] = (float)(vector[k]/length);
                    vectors[batch[j].Index] = vector;
                    if (batch[j].Index > 0) cache.Set(batch[j].Key, vector, new MemoryCacheEntryOptions {
                        Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15)
                    });
                }
            }
            if (vectors.Any(v => v.Length != vectors[0].Length)) { cache.Compact(1); throw new InvalidDataException(); }
            return vectors;
        }
        finally { gate.Release(); }
    }
    private sealed record EmbeddingResult(float[][] Embeddings);
}

public static class KnowledgeRetrieval
{
    public sealed record Request(string? Query, bool Semantic = false, Guid? CampaignId = null, int? CampaignRevision = null);
    public sealed record Source(string Kind, string Id, int Revision, int Position, string Title, string Text);
    private sealed record Match(Source Source, double Score);

    public static void MapKnowledgeRetrieval(this WebApplication app)
    {
        app.MapPost("/api/v1/products/{productId:guid}/knowledge/retrieve", Retrieve)
            .RequireAuthorization();
    }

    private static async Task<IResult> Retrieve(Guid productId, Request input, ClaimsPrincipal user, HttpResponse response,
        ProductKnowledgeService service, EllamDbContext db, AiSettingsStore store, LocalEmbeddings embeddings, CancellationToken ct)
    {
        response.Headers.CacheControl = "private, no-store";
        var query = input.Query?.Trim();
        if (query is not { Length: >= 2 and <= 300 } || !query.Any(char.IsLetterOrDigit)) return Results.BadRequest();
        var privileged = user.IsInRole(AppRoles.Owner) || user.IsInRole(AppRoles.Admin);
        CampaignKnowledge? snapshot = null;
        if (input.CampaignId is Guid campaignId)
        {
            var campaign = await db.Campaigns.AsNoTracking().SingleOrDefaultAsync(c =>
                c.Id == campaignId && c.ProductId == productId && c.Revision == input.CampaignRevision, ct);
            if (campaign == null || !await db.Products.AnyAsync(p => p.Id == productId &&
                p.Status == ProductStatus.Active && p.UpdatedAt == campaign.ProductUpdatedAt,ct))
                return Results.Conflict(new {error = "نسخهٔ محصول یا کمپین تغییر کرده است. پیش‌نمایش را تازه کنید."});
            if (campaign.Status != CampaignStatus.Draft)
            {
                var json = await db.CampaignEvents.AsNoTracking().Where(e => e.CampaignId == campaignId &&
                    e.Action == "SubmittedForReview" && e.Revision <= campaign.Revision)
                    .OrderByDescending(e => e.Revision).Select(e => e.SnapshotJson).FirstOrDefaultAsync(ct);
                if (json != null)
                {
                    using var saved = JsonDocument.Parse(json);
                    if (saved.RootElement.TryGetProperty("Knowledge",out var pinnedVersions))
                        snapshot = pinnedVersions.Deserialize<CampaignKnowledge>();
                }
                if (snapshot == null) return Results.Conflict(new {error = "نسخهٔ دانش برای این کمپین قدیمی ثبت نشده است. ارسال مجدد برای بازبینی لازم است."});
            }
        }
        var knowledge = await service.Get(productId, ct);
        if (knowledge == null) return Results.NotFound();
        var sources = knowledge.Fields.Where(x => x.Status == "Confirmed" && !string.IsNullOrWhiteSpace(x.Value) &&
                (snapshot == null || snapshot.Answers.GetValueOrDefault(x.Key) == x.Revision))
            .Select(x => new Source("answer", x.Key, x.Revision, 0, x.Question, x.Value!)).ToList();
        var documents = db.Set<KnowledgeDocument>().AsNoTracking().Where(d =>
            d.ProductId == productId && d.Status == "Approved" && (privileged || d.SourceFileId == null));
        var chunks = from c in db.Set<KnowledgeDocumentChunk>().AsNoTracking()
                     join d in documents on c.DocumentId equals d.Id
                     where d.Revision == c.Revision
                     orderby d.Id, c.Position
                     select new { d.Id, d.Revision, c.Position, d.Title, c.Content };
        var terms = Words(query);
        var ranked = sources.Select(x => new Match(x, Lexical(x,terms))).ToList();
        int count = ranked.Count;
        await foreach (var row in chunks.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (snapshot != null && snapshot.Documents.GetValueOrDefault(row.Id) != row.Revision) continue;
            var item = new Source("document", row.Id.ToString(), row.Revision, row.Position, row.Title, row.Content);
            ranked.Add(new Match(item, Lexical(item,terms)));
            count++;
            if (ranked.Count >= 256) ranked = ranked.OrderByDescending(x => x.Score).Take(96).ToList();
        }
        ranked = ranked.OrderByDescending(x => x.Score).Take(96).ToList();
        var semantic = false;
        string? warning = null;
        if (input.Semantic && ranked.Count > 0)
        {
            try
            {
                var settings = await store.GetForAnalysisAsync(ct);
                if (settings?.EmbeddingModel == null) throw new InvalidOperationException();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(120));
                var texts = ranked.Select(x => x.Source.Title + "\n" + x.Source.Text).Prepend(query).ToArray();
                var vectors = await embeddings.Encode(settings, texts, timeout.Token);
                for (int i=0;i<ranked.Count;i++)
                {
                    var similarity = vectors[0].Zip(vectors[i+1],(x,y) => (double)x*y).Sum();
                    var lexical = ranked[i].Score;
                    ranked[i] = ranked[i] with { Score = lexical == 0 && similarity < 0.45 ? 0 :
                        0.55 * Math.Max(0,similarity) + 0.45 * lexical };
                }
                semantic = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is InvalidOperationException or
                HttpRequestException or JsonException or IOException or CryptographicException or TimeoutException or
                OperationCanceledException or UnauthorizedAccessException or NotSupportedException)
            { warning = "مدل برداری محلی در دسترس نبود. فقط نتایج جستجوی واژه‌ای نمایش داده می‌شود."; }
        }
        var best = ranked.Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(8).ToList();
        // A reviewer may have withdrawn evidence while the model was running.
        var ids = best.Where(x => x.Source.Kind == "document").Select(x => Guid.Parse(x.Source.Id)).Distinct().ToArray();
        var versions = await documents.Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id,d => d.Revision,ct);
        var latest = await service.Get(productId, ct);
        if (latest == null) return Results.NotFound();
        var items = best.Where(x => x.Source.Kind == "document"
            ? versions.GetValueOrDefault(Guid.Parse(x.Source.Id)) == x.Source.Revision
            : latest.Fields.Any(f => f.Key == x.Source.Id && f.Status == "Confirmed" && f.Revision == x.Source.Revision &&
                                       f.Value == x.Source.Text)).Select(x => x.Source).ToArray();
        if (input.CampaignId.HasValue && !await db.Campaigns.AnyAsync(c => c.Id == input.CampaignId &&
            c.Revision == input.CampaignRevision && c.ProductId == productId && db.Products.Any(p =>
                p.Id == productId && p.Status == ProductStatus.Active && p.UpdatedAt == c.ProductUpdatedAt),ct))
            return Results.Conflict(new {error = "در حین جستجو اطلاعات کمپین تغییر کرد."});
        // Scores rank sources, they are not calibrated probabilities of factual correctness.
        var first = items.FirstOrDefault();
        var exact = first != null && first.Text.Contains(query,StringComparison.OrdinalIgnoreCase);
        return Results.Ok(new { items, semantic, warning, totalSources = count, shortlisted = ranked.Count,
            pinned = snapshot != null, answer = first?.Text,
            evidence_ids = items.Select(x => $"{x.Kind}:{x.Id}:{x.Revision}:{x.Position}"),
            confidence = first == null ? "none" : exact ? "exact_excerpt" : "related_excerpt",
            escalation_reason = first == null ? "no_approved_evidence" : exact ? null : "verify_relevance" });
    }

    static string[] Words(string value) => Regex.Split(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
        .Replace('ي','ی').Replace('ك','ک').Replace('ى','ی'), @"[^\p{L}\p{Nd}]+")
        .Where(w => w.Length > 0 && w is not ("و" or "یا" or "از" or "در" or "به" or "با" or "است" or "آیا" or "را"))
        .Distinct(StringComparer.Ordinal).ToArray();

    static double Lexical(Source source, string[] words)
    {
        if (words.Length == 0) return 0;
        var tokens = Words(source.Title + " " + source.Text).ToHashSet(StringComparer.Ordinal);
        return (double)words.Count(tokens.Contains) / words.Length;
    }
}
