using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record SourcePageAiRequest(string Url, bool AllowExternalTransfer = false);

// Analyze an arbitrary in-scope source page without mutating stored organizations.
// AI output remains an untrusted, evidence-checked preview.
public static class SourcePageAiEndpoint
{
    public static async Task<IResult> Handle(Guid sourceId, SourcePageAiRequest request, EllamDbContext db, IStoredPages pages, AiSettingsStore settingsStore, CancellationToken ct)
    {
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        if (source is null) return Results.NotFound();
        if (source.Status != SourceReviewStatus.Approved || !CrawlHandler.TryCanonical(request.Url, source.BaseUrl, out var target))
            return Results.Conflict(new { error = "منبع تأیید نشده یا نشانی صفحه خارج از محدوده منبع است." });
        if (!await SourceAccessGuard.IsPublic(db, sourceId, ct)) return SourceAccessGuard.NotReady();
        try
        {
            var settings = await settingsStore.GetForAnalysisAsync(ct);
            if (!BusinessPageAiAnalyzer.IsProviderAllowed(settings, request.AllowExternalTransfer))
                return Results.Conflict(new { error = "تنظیمات هوش مصنوعی معتبر نیست." });
            var fetched = await pages.Read(source.Id, target, ct);
            if (fetched.Observation.SourceUrl != target || string.IsNullOrWhiteSpace(fetched.Content) || fetched.Content.Length > 24000)
                return Results.UnprocessableEntity(new { error = "متن معتبر صفحه منبع در دسترس نیست." });
            if (!await IsCurrent(db, sourceId, source.Revision, ct))
                return Results.Conflict(new { error = "منبع هنگام دریافت تغییر کرده است." });
            var suggestions = await new BusinessPageAiAnalyzer(settingsStore).AnalyzeAsync(fetched.Content, settings, request.AllowExternalTransfer, ct);
            if (!await IsCurrent(db, sourceId, source.Revision, ct))
                return Results.Conflict(new { error = "منبع هنگام تحلیل تغییر کرده است." });
            return Results.Ok(new { url = target, observedAt = fetched.ObservedAt, provider = settings!.Provider, suggestions });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (DiscoveryPreviewException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
        catch (BusinessPageAiException ex)
        {
            var status = ex.Code == "BUSINESS_AI_TIMEOUT" ? 504 : ex.Retryable ? 503 : 502;
            return Results.Json(new { error = ex.Message, code = ex.Code }, statusCode: status);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException or NotSupportedException)
        { return Results.Problem("تحلیل صفحه فعلاً در دسترس نیست؛ تنظیمات هوش مصنوعی و دریافت منبع را بررسی کنید.", statusCode: 503); }
    }

    private static async Task<bool> IsCurrent(EllamDbContext db, Guid id, int revision, CancellationToken ct) =>
        await SourceAccessGuard.IsPublic(db, id, ct) && await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == id && x.Status == SourceReviewStatus.Approved && x.Revision == revision, ct);
}
