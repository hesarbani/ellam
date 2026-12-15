using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record OrganizationAiPreviewRequest(bool AllowExternalTransfer = false);

public static class OrganizationAiPreviewEndpoint
{
    public static async Task<IResult> Handle(Guid id, OrganizationAiPreviewRequest request, EllamDbContext db, IDiscoveryPreview preview, AiSettingsStore settingsStore, CancellationToken ct)
    {
        var initial = await db.Organizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (initial is null || initial.MergedIntoOrganizationId is not null) return Results.NotFound();
        if (initial.SourceId is null) return Results.Conflict(new { error = "برای این کسب‌وکار منبعی ثبت نشده است." });
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == initial.SourceId, ct);
        if (source is null || source.Status != SourceReviewStatus.Approved || !CrawlHandler.TryCanonical(initial.SourceUrl, source.BaseUrl, out var target) || target != initial.SourceUrl)
            return Results.Conflict(new { error = "منبع تأیید نشده یا نشانی کسب‌وکار خارج از محدوده منبع است." });
        if (!await SourceAccessGuard.IsPublic(db, source.Id, ct)) return SourceAccessGuard.NotReady();
        try
        {
            var settings = await settingsStore.GetForAnalysisAsync(ct);
            if (settings?.Provider == "OpenAI" && !request.AllowExternalTransfer)
                return Results.Conflict(new { error = "برای ارسال متن صفحه به OpenAI رضایت صریح لازم است." });
            if (!BusinessPageAiAnalyzer.IsProviderAllowed(settings, request.AllowExternalTransfer))
                return Results.Conflict(new { error = "تنظیمات هوش مصنوعی معتبر نیست." });
            var fetched = await preview.FetchForAi(target, new Uri(source.BaseUrl).IdnHost, ct);
            if (fetched.Observation.SourceUrl != target || string.IsNullOrWhiteSpace(fetched.Content) || fetched.Content.Length > 24000)
                return Results.UnprocessableEntity(new { error = "متن معتبر صفحه منبع در دسترس نیست." });
            if (!await IsCurrent(db, id, source.Id, source.Revision, target, ct))
                return Results.Conflict(new { error = "منبع یا کسب‌وکار هنگام دریافت تغییر کرده است." });
            var analyzer = new BusinessPageAiAnalyzer(settingsStore);
            var suggestions = await analyzer.AnalyzeAsync(fetched.Content, settings, request.AllowExternalTransfer, ct);
            if (!await IsCurrent(db, id, source.Id, source.Revision, target, ct))
                return Results.Conflict(new { error = "منبع یا کسب‌وکار هنگام تحلیل تغییر کرده است." });
            return Results.Ok(new { provider = settings!.Provider, suggestions });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (DiscoveryPreviewException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
        catch (Exception ex) when (ex is BusinessPageAiException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException or NotSupportedException)
        { return Results.Problem("تحلیل صفحه فعلاً در دسترس نیست؛ تنظیمات هوش مصنوعی و دریافت منبع را بررسی کنید.", statusCode: 503); }
    }

    private static async Task<bool> IsCurrent(EllamDbContext db, Guid id, Guid sourceId, int revision, string url, CancellationToken ct) =>
        await SourceAccessGuard.IsPublic(db, sourceId, ct) &&
        await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId && x.Status == SourceReviewStatus.Approved && x.Revision == revision, ct) &&
        await db.Organizations.AsNoTracking().AnyAsync(x => x.Id == id && x.MergedIntoOrganizationId == null && x.SourceId == sourceId && x.SourceUrl == url, ct);
}
