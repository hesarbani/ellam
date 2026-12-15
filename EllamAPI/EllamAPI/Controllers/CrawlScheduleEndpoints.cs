using System.Data;
using System.Text.RegularExpressions;
using System.Text.Json;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class CrawlScheduleEndpoints
{
    public static void MapCrawlScheduleEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/crawl-schedule").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("", async (Guid sourceId, EllamDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            if (!IsDivar(source.BaseUrl)) return Results.Conflict(new { error = "خزش دوره‌ای برای این منبع پشتیبانی نمی‌شود." });
            var schedule = await db.CrawlSchedules.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            var counts = await db.CrawlAdvertisementIndex.AsNoTracking().Where(x => x.SourceId == sourceId).GroupBy(x => x.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Status, x => x.Count, ct);
            var targets = schedule is null ? new[] { "https://divar.ir/s/iran" } : ReadTargets(schedule);
            return Results.Ok(new { enabled = schedule?.Enabled ?? false, continuousEnabled = schedule?.ContinuousEnabled ?? false, continuousAvailable = config.GetValue("Crawl:ContinuousDivarEnabled", false), listingUrl = schedule?.ListingUrl ?? "https://divar.ir/s/iran", targetUrls = targets, supportsMultipleTargets = true, intervalSeconds = schedule?.IntervalSeconds ?? 60, processingPerMinute = schedule?.ProcessingPerMinute ?? 1, revision = schedule?.Revision ?? 0, nextRunAt = schedule?.NextRunAt, lastRunAt = schedule?.LastRunAt, lastErrorCode = schedule?.LastErrorCode, pendingCount = counts.GetValueOrDefault("Pending"), processedCount = counts.GetValueOrDefault("Completed"), skippedCount = counts.GetValueOrDefault("Skipped"), failedCount = counts.GetValueOrDefault("NeedsReview") });
        });
        group.MapGet("/items", async (Guid sourceId, int? page, int? pageSize, string? status, EllamDbContext db, CancellationToken ct) =>
        {
            var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            if (!IsDivar(source.BaseUrl)) return Results.Conflict(new { error = "خزش دوره‌ای برای این منبع پشتیبانی نمی‌شود." });
            if (status is not (null or "Pending" or "Processing" or "Completed" or "Skipped" or "NeedsReview")) return Results.BadRequest();
            var p = Math.Clamp(page ?? 1, 1, 1_000_000); var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var query = db.CrawlAdvertisementIndex.AsNoTracking().Where(x => x.SourceId == sourceId && (status == null || x.Status == status));
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).Select(x => new { x.Id, x.ExternalId, x.Url, x.Status, x.LastErrorCode, x.CreatedAt, x.UpdatedAt }).ToListAsync(ct);
            return Results.Ok(new { items, total, page = p, pageSize = size });
        });
        group.MapPut("", async (Guid sourceId, CrawlScheduleRequest input, EllamDbContext db, DivarContinuousSession continuous, IConfiguration config, CancellationToken ct) =>
        {
            if (input.IntervalSeconds is < 60 or > 86400 || input.ProcessingPerMinute != 1 || input.Revision < 0 || !TryNormalizeTargets(input.TargetUrls ?? [input.ListingUrl], out var targets)) return Results.BadRequest(new { error = "نشانی فهرست‌ها یا بازه و تعداد پردازش معتبر نیست." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
            if (source is null) return Results.NotFound();
            if (!IsDivar(source.BaseUrl)) return Results.Conflict(new { error = "خزش دوره‌ای برای این منبع پشتیبانی نمی‌شود." });
            if (input.Enabled && (source.Status != SourceReviewStatus.Approved || !await db.SourceAccessSettings.AnyAsync(x => x.SourceId == sourceId && x.Mode == "BrowserSession", ct))) return Results.Conflict(new { error = "برای فعال‌سازی، منبع باید تأیید و دسترسی مرورگری آن تنظیم شده باشد." });
            var schedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={sourceId}").SingleOrDefaultAsync(ct);
            if ((schedule?.Revision ?? 0) != input.Revision) return Results.Conflict(new { error = "تنظیمات تغییر کرده است؛ صفحه را به‌روزرسانی کنید." });
            var useContinuous = input.ContinuousEnabled ?? schedule?.ContinuousEnabled ?? false;
            if (input.Enabled && useContinuous && !config.GetValue("Crawl:ContinuousDivarEnabled", false)) return Results.Conflict(new { error = "خزش پیوسته در پیکربندی سرور در دسترس نیست." });
            if (schedule is null) { schedule = new CrawlSchedule { SourceId = sourceId }; db.CrawlSchedules.Add(schedule); }
            var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
            if (input.Enabled && !schedule.Enabled) schedule.LastErrorCode = null;
            schedule.Enabled = input.Enabled; schedule.ContinuousEnabled = useContinuous; schedule.ListingUrl = targets[0]; schedule.TargetUrlsJson = JsonSerializer.Serialize(targets); schedule.TargetCursor = 0;
            schedule.IntervalSeconds = input.IntervalSeconds; schedule.ProcessingPerMinute = input.ProcessingPerMinute;
            schedule.Revision++; schedule.NextRunAt = input.Enabled ? now : null;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            if (!input.Enabled || !useContinuous) await continuous.ReleaseAsync(sourceId, ct);
            return Results.Ok(new { schedule.Enabled, schedule.ListingUrl, schedule.IntervalSeconds, schedule.ProcessingPerMinute, schedule.Revision, schedule.NextRunAt, schedule.LastRunAt });
        });
    }

    private static bool IsDivar(string value) => Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IdnHost == "divar.ir" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.AbsolutePath == "/" && u.Query.Length == 0 && u.Fragment.Length == 0;
    private static bool IsListingUrl(string? value) => !string.IsNullOrWhiteSpace(value) && CrawlHandler.TryCanonical(value, "https://divar.ir/", out _) && Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IdnHost == "divar.ir" && u.IsDefaultPort && u.UserInfo.Length == 0 && u.Query.Length == 0 && u.Fragment.Length == 0 && Regex.IsMatch(u.AbsolutePath, @"\A/s/[^/]+(?:/[^/]+)*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking) && value.Length <= 1000;

    public static bool TryNormalizeTargets(string[]? values, out string[] targets)
    {
        targets = [];
        if (values is not { Length: >= 1 and <= 10 } || values.Any(x => !IsListingUrl(x))) return false;
        var normalized = values.Select(x => new Uri(x).AbsoluteUri).ToArray();
        if (normalized.Any(x => x.Length > 1000) || normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length) return false;
        targets = normalized; return true;
    }

    public static string[]? ReadTargets(CrawlSchedule schedule)
    {
        try
        {
            if (schedule.TargetUrlsJson is { Length: > 12000 }) return null;
            var values = schedule.TargetUrlsJson is null ? new[] { schedule.ListingUrl } : JsonSerializer.Deserialize<string[]>(schedule.TargetUrlsJson);
            return TryNormalizeTargets(values, out var targets) ? targets : null;
        }
        catch (JsonException) { return null; }
    }
}
public sealed record CrawlScheduleRequest(bool Enabled, string ListingUrl, int IntervalSeconds, int ProcessingPerMinute, int Revision, string[]? TargetUrls = null, bool? ContinuousEnabled = null);
