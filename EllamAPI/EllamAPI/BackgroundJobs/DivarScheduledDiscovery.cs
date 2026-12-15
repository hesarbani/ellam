using System.Data;
using System.Text.RegularExpressions;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public sealed class DivarScheduledDiscovery(EllamDbContext db, IJobQueue queue, IDivarListingRunner listing, IConfiguration? config = null, DivarContinuousSession? continuous = null) : IJobHandler
{
    public const string Kind = "divar-discovery";
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken ct)
    {
        var parts = lease.Payload.Split(':');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var sourceId) || !int.TryParse(parts[1], out var revision)) return new(JobFailure.Permanent, "INVALID_SCHEDULE");
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        var schedule = await db.CrawlSchedules.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || !IsDivarOrigin(source.BaseUrl) || schedule is not { Enabled: true } || schedule.Revision != revision || access?.Mode != "BrowserSession") return JobResult.Success();
        if (schedule.ContinuousEnabled && (config?.GetValue("Crawl:ContinuousDivarEnabled", false) != true || continuous is null))
        {
            if (continuous is not null) await continuous.ReleaseAsync(sourceId, ct);
            return JobResult.Defer(300);
        }
        var targets = CrawlScheduleEndpoints.ReadTargets(schedule);
        if (targets is null || schedule.TargetCursor < 0)
        {
            await StopAsync(db, lease, sourceId, revision, "INVALID_SCHEDULE_TARGETS", ct);
            return new(JobFailure.Permanent, "INVALID_SCHEDULE_TARGETS");
        }
        var listingUrl = targets[schedule.TargetCursor % targets.Length];
        var remaining = await DomainRequestThrottle.TryReserveAsync(db, "divar.ir", TimeSpan.FromSeconds(15), ct);
        if (remaining > TimeSpan.Zero) return JobResult.Defer(Math.Clamp((int)Math.Ceiling(remaining.TotalSeconds), 1, 86400));
        (DivarListingObservation? observed, string? error) result;
        try
        {
            result = schedule.ContinuousEnabled
                ? await continuous!.ObserveListing(sourceId, listingUrl, ct, token => DivarContinuousAuthorization.IsCurrentAsync(db, config!, lease, sourceId, source.Revision, access.Revision, revision, null, token))
                : await listing.Observe(sourceId, listingUrl, ct);
        }
        catch (DivarObservationRevoked) { return JobResult.Defer(300); }
        var (observed, error) = result;
        if (observed is null)
        {
            if (error == "PROFILE_IN_USE") return JobResult.Defer(60);
            if (error == "LISTING_SHARED_BUDGET_EXHAUSTED") return JobResult.Defer(3600);
            if (error == "LISTING_REQUEST_BUDGET_EXHAUSTED") return JobResult.Defer(90);
            if (error is "LISTING_NO_VISIBLE_LINKS" or "LISTING_NO_SUPPORTED_LINKS")
                return await AdvanceEmptyTargetAsync(db, lease, sourceId, source.Revision, access.Revision, revision, schedule.TargetCursor, targets.Length, ct);
            if (error is "LISTING_TIMEOUT" or "LISTING_BROWSER_FAILED" or "LISTING_HTTP_ERROR" or "LISTING_NAVIGATION_FAILED" or "CONTINUOUS_NAVIGATION_FAILED" or "CONTINUOUS_PROCESS_FAILED") return new(JobFailure.Retryable, error);
            if (error is "LISTING_RATE_LIMITED" or "LISTING_ACCESS_DENIED" or "LISTING_ACCESS_CHALLENGE" or "LISTING_AUTH_REQUIRED")
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
            await StopAsync(db, lease, sourceId, revision, error ?? "LISTING_PROCESS_ERROR", ct);
            return new(JobFailure.Permanent, error ?? "LISTING_PROCESS_ERROR");
        }
        if (observed.Advertisements is null || observed.Advertisements.Length > 200) return new(JobFailure.Permanent, "LISTING_INVALID_OUTPUT");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await OwnsAsync(db, lease, ct)) return JobResult.Success();
        var lockedSource = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var lockedSchedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={sourceId}").SingleOrDefaultAsync(ct);
        var checkedAccess = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (lockedSource?.Revision != source.Revision || lockedSource.Status != SourceReviewStatus.Approved || lockedSchedule is not { Enabled: true } || lockedSchedule.Revision != revision || checkedAccess?.Revision != access.Revision || checkedAccess.Mode != "BrowserSession") return JobResult.Success();
        foreach (var url in observed.Advertisements.Distinct(StringComparer.Ordinal))
        {
            if (!CrawlHandler.TryCanonical(url, source.BaseUrl, out var canonical) || canonical != url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Query.Length != 0 || uri.Fragment.Length != 0) continue;
            var match = Regex.Match(uri.AbsolutePath, @"\A/v/[^/]+/([A-Za-z0-9_-]{1,80})\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            if (!match.Success) continue;
            var id = match.Groups[1].Value;
            var existing = await db.CrawlAdvertisementIndex.SingleOrDefaultAsync(x => x.SourceId == sourceId && x.ExternalId == id, ct);
            if (existing is not null)
            {
                RefreshPendingListing(existing, listingUrl, source.Revision, access.Revision);
                continue;
            }
            var item = new CrawlAdvertisementIndex { SourceId = sourceId, ExternalId = id, Url = url, ListingUrl = listingUrl, SourceRevision = source.Revision, AccessRevision = access.Revision };
            item.JobId = await queue.EnqueueAsync(DivarScheduledAdvertisement.Kind, $"{sourceId:N}:{id}", item.Id.ToString("N"), DateTimeOffset.UtcNow, ct);
            db.CrawlAdvertisementIndex.Add(item); await db.SaveChangesAsync(ct);
        }
        lockedSchedule.LastRunAt = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
        lockedSchedule.TargetCursor = (schedule.TargetCursor % targets.Length + 1) % targets.Length;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
    }

    // Called only after the discovery lease and source/schedule revisions are fenced.
    // Preserve the original URL, job and revisions; do not revive terminal items.
    public static bool RefreshPendingListing(CrawlAdvertisementIndex item, string listingUrl, int sourceRevision, int accessRevision)
    {
        if (item.Status != "Pending" || item.SourceRevision != sourceRevision || item.AccessRevision != accessRevision || item.ListingUrl == listingUrl) return false;
        item.ListingUrl = listingUrl;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        return true;
    }

    internal static Task<bool> OwnsAsync(EllamDbContext db, JobLease lease, CancellationToken ct) => db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct);

    private static async Task<JobResult> AdvanceEmptyTargetAsync(EllamDbContext db, JobLease lease, Guid sourceId, int sourceRevision, int accessRevision, int scheduleRevision, int observedCursor, int targetCount, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await OwnsAsync(db, lease, ct)) return JobResult.Success();
        var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var schedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={sourceId}").SingleOrDefaultAsync(ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != sourceRevision ||
            schedule is not { Enabled: true } || schedule.Revision != scheduleRevision || schedule.TargetCursor != observedCursor ||
            access?.Mode != "BrowserSession" || access.Revision != accessRevision) return JobResult.Success();
        schedule.TargetCursor = (observedCursor % targetCount + 1) % targetCount;
        schedule.LastRunAt = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return JobResult.Success();
    }

    public static bool IsDivarOrigin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.IdnHost == "divar.ir" && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

    internal static async Task StopAsync(EllamDbContext db, JobLease lease, Guid sourceId, int revision, string error, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await OwnsAsync(db, lease, ct)) return;
        await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var schedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={sourceId}").SingleOrDefaultAsync(ct);
        if (schedule is { Enabled: true } && schedule.Revision == revision) { schedule.Enabled = false; schedule.Revision++; schedule.NextRunAt = null; schedule.LastErrorCode = error; await db.SaveChangesAsync(ct); }
        await tx.CommitAsync(ct);
    }
}
