using System.Data;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public sealed class DivarScheduledAdvertisement(EllamDbContext db, IConfiguration config, IDivarAdRunner browser, DivarContinuousSession? continuous = null) : IJobHandler
{
    public const string Kind = "divar-advertisement";
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken ct)
    {
        if (!Guid.TryParseExact(lease.Payload, "N", out var id)) return new(JobFailure.Permanent, "INVALID_AD");
        var item = await db.CrawlAdvertisementIndex.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.JobId == lease.Id, ct);
        if (item is null || item.Status != "Pending") return JobResult.Success();
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.SourceId, ct);
        var schedule = await db.CrawlSchedules.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == item.SourceId, ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == item.SourceId, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != item.SourceRevision || access?.Revision != item.AccessRevision || access.Mode != "BrowserSession") return await MarkChangedAsync(lease, item.Id, ct);
        if (schedule is not { Enabled: true }) return JobResult.Defer(300);
        if (schedule.ContinuousEnabled && (!config.GetValue("Crawl:ContinuousDivarEnabled", false) || continuous is null))
        {
            if (continuous is not null) await continuous.ReleaseAsync(item.SourceId, ct);
            return JobResult.Defer(300);
        }
        var targets = CrawlScheduleEndpoints.ReadTargets(schedule);
        if (targets is null) { await DivarScheduledDiscovery.StopAsync(db, lease, item.SourceId, schedule.Revision, "INVALID_SCHEDULE_TARGETS", ct); return new(JobFailure.Permanent, "INVALID_SCHEDULE_TARGETS"); }
        var listingUrl = item.ListingUrl ?? schedule.ListingUrl;
        if (schedule.ContinuousEnabled && !targets.Contains(listingUrl, StringComparer.Ordinal))
            return await MarkContactReviewAsync(lease, item, schedule.Revision, "CONTINUOUS_SCOPE_CHANGED", ct);
        var remaining = await DomainRequestThrottle.TryReserveAsync(db, "divar.ir", TimeSpan.FromSeconds(15), ct);
        if (remaining > TimeSpan.Zero) return JobResult.Defer(Math.Clamp((int)Math.Ceiling(remaining.TotalSeconds), 1, 86400));
        if (!schedule.ContinuousEnabled)
        {
            var quota = await DivarContactThrottle.TryAcquireAsync(db, config, ct);
            if (!quota.Allowed) return JobResult.Defer(Math.Clamp((int)Math.Ceiling(quota.RetryAfter.TotalSeconds), 1, 86400));
        }
        BrowserPreviewResult? result;
        try { result = schedule.ContinuousEnabled
                ? await continuous!.ObserveAdvertisement(item.SourceId, listingUrl, item.Url, ct, async token => {
                    // This callback runs inside the browser's serialization gate,
                    // immediately before reserving quota and opening the ad.
                    if (!await DivarContinuousAuthorization.IsCurrentAsync(db, config, lease, item.SourceId, item.SourceRevision, item.AccessRevision, schedule.Revision, item.Id, token))
                        throw new DivarObservationRevoked();
                    var quota = await DivarContactThrottle.TryAcquireAsync(db, config, token);
                    return quota.Allowed ? null : quota.RetryAfter;
                }, token => DivarContinuousAuthorization.IsCurrentAsync(db, config, lease, item.SourceId, item.SourceRevision, item.AccessRevision, schedule.Revision, item.Id, token))
                : await browser.Observe(item.SourceId, item.Url, ct); }
        catch (DivarObservationRevoked) { return JobResult.Defer(300); }
        catch (DivarContactDeferred deferred) { return JobResult.Defer(Math.Clamp((int)Math.Ceiling(deferred.RetryAfter.TotalSeconds), 1, 86400)); }
        catch (BrowserPreviewFailure failure)
        {
            if (failure.Code == "CONTINUOUS_AD_NOT_VISIBLE") return await MarkNotVisibleAsync(lease, item, schedule.Revision, ct);
            if (failure.Code == "PROFILE_IN_USE") return JobResult.Defer(60);
            if (failure.Code == "BROWSER_SHARED_BUDGET_EXHAUSTED") return JobResult.Defer(3600);
            if (failure.Code == "BROWSER_REQUEST_BUDGET_EXHAUSTED") return JobResult.Defer(90);
            if (failure.Code == "BROWSER_FETCH_FAILED") return new(JobFailure.Retryable, failure.Code);
            if (failure.Code is "BROWSER_RATE_LIMITED" or "BROWSER_ACCESS_DENIED" or "BROWSER_AUTH_REQUIRED" or "BROWSER_ACCESS_CHALLENGE")
            {
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
                await DivarContactThrottle.DeferAsync(db, ct);
            }
            await DivarScheduledDiscovery.StopAsync(db, lease, item.SourceId, schedule.Revision, failure.Code, ct);
            return new(JobFailure.Retryable, failure.Code);
        }
        if (result is null) return new(JobFailure.Retryable, "DIVAR_PREVIEW_UNAVAILABLE");
        if (result.ContactState == "unavailable")
        {
            var error = result.ContactResult?.ErrorCode ?? "DIVAR_CONTACT_UNAVAILABLE";
            if (error == "CONTACT_RESPONSE_TIMEOUT") return new(JobFailure.Retryable, error);
            if (error is "CONTACT_RATE_LIMITED" or "CONTACT_ACCESS_DENIED")
            {
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
                await DivarContactThrottle.DeferAsync(db, ct);
            }
            if (error is "CONTACT_RATE_LIMITED" or "CONTACT_ACCESS_DENIED")
            {
                await DivarScheduledDiscovery.StopAsync(db, lease, item.SourceId, schedule.Revision, error, ct);
                return new(JobFailure.Retryable, error);
            }
            return await MarkContactReviewAsync(lease, item, schedule.Revision, error, ct);
        }
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await DivarScheduledDiscovery.OwnsAsync(db, lease, ct)) return JobResult.Success();
        var lockedSource = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={item.SourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var lockedSchedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={item.SourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var checkedAccess = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == item.SourceId, ct);
        var current = await db.CrawlAdvertisementIndex.SingleOrDefaultAsync(x => x.Id == item.Id && x.Status == "Pending" && x.JobId == lease.Id, ct);
        if (current is null) return JobResult.Success();
        if (lockedSource is not { Status: SourceReviewStatus.Approved } || lockedSource.Revision != item.SourceRevision || checkedAccess?.Revision != item.AccessRevision || checkedAccess.Mode != "BrowserSession")
        {
            current.Status = "NeedsReview"; current.LastErrorCode = "SOURCE_ACCESS_CHANGED"; current.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
        }
        if (lockedSchedule is not { Enabled: true } || lockedSchedule.Revision != schedule.Revision) return JobResult.Defer(300);
        if (result.Observation.SourceUrl != item.Url)
        {
            current.Status = "NeedsReview"; current.LastErrorCode = "DIVAR_URL_MISMATCH"; current.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
        }
        if (result.ContactState == "phone" && result.ContactResult is { Status: "completed", Phones.Length: > 0 })
        {
            var value = new DivarAdvertisementObservation(source.Id, source.Revision, access.Revision, item.Url, result.Observation.Title, null, result.ContactState, result.ContactResult.Phones, result.CategoryPath);
            AdvertisementPartyEvidence? evidence = result.Advertiser is { Kind: "person", Reason: "explicit_advertiser_type" } && result.Advertiser.Evidence.SequenceEqual(new[] { "explicit_person_type" }) ? new("advertiser_type", "شخصی", null, null) : null;
            if (result.ProfessionalProfile is { BusinessName: not null } profile && result.Advertiser.Kind != "person" && result.Advertiser.Reason != "conflicting_evidence") evidence = new("divar_pro_profile", profile.ProfileUrl, "advertiser_name", profile.BusinessName, result.Location?.Address, result.Location?.Latitude, result.Location?.Longitude);
            var (saved, _) = await new DivarPreviewImporter(db).ImportAsync(value, evidence, ct);
            if (saved.Disposition != DivarAdvertisementDisposition.Saved)
            {
                current.Status = "NeedsReview"; current.LastErrorCode = "DIVAR_SAVE_REJECTED"; current.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
            }
            current.Status = "Completed";
        }
        else if (result.ContactState == "chat_only") current.Status = "Skipped";
        else
        {
            current.Status = "NeedsReview"; current.LastErrorCode = "DIVAR_INVALID_CONTACT"; current.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
        }
        current.LastErrorCode = null; current.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
    }

    private async Task<JobResult> MarkNotVisibleAsync(JobLease lease, CrawlAdvertisementIndex item, int revision, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await DivarScheduledDiscovery.OwnsAsync(db, lease, ct)) return JobResult.Success();
        var schedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={item.SourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var current = await db.CrawlAdvertisementIndex.SingleOrDefaultAsync(x => x.Id == item.Id && x.Status == "Pending" && x.JobId == lease.Id, ct);
        if (current is null) return JobResult.Success();
        if (schedule is not { Enabled: true } || schedule.Revision != revision) return JobResult.Defer(300);
        // A concurrent discovery can move this pending ad to a newly selected
        // listing. Do not apply a stale absence result to that new location.
        if ((current.ListingUrl ?? schedule.ListingUrl) != (item.ListingUrl ?? schedule.ListingUrl)) return JobResult.Defer(1);
        current.LastErrorCode = "CONTINUOUS_AD_NOT_VISIBLE"; current.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return JobResult.Defer(3600);
    }

    private async Task<JobResult> MarkChangedAsync(JobLease lease, Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await DivarScheduledDiscovery.OwnsAsync(db, lease, ct)) return JobResult.Success();
        var current = await db.CrawlAdvertisementIndex.SingleOrDefaultAsync(x => x.Id == id && x.JobId == lease.Id && x.Status == "Pending", ct);
        if (current is not null) { current.Status = "NeedsReview"; current.LastErrorCode = "SOURCE_ACCESS_CHANGED"; current.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); }
        await tx.CommitAsync(ct); return JobResult.Success();
    }

    private async Task<JobResult> MarkContactReviewAsync(JobLease lease, CrawlAdvertisementIndex item, int revision, string error, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await DivarScheduledDiscovery.OwnsAsync(db, lease, ct)) return JobResult.Success();
        var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={item.SourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var schedule = await db.CrawlSchedules.FromSqlInterpolated($"SELECT * FROM [CrawlSchedules] WITH (UPDLOCK,HOLDLOCK) WHERE [SourceId]={item.SourceId}").AsNoTracking().SingleOrDefaultAsync(ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == item.SourceId, ct);
        var current = await db.CrawlAdvertisementIndex.SingleOrDefaultAsync(x => x.Id == item.Id && x.Status == "Pending" && x.JobId == lease.Id, ct);
        if (current is null) return JobResult.Success();
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != item.SourceRevision || access?.Revision != item.AccessRevision || access.Mode != "BrowserSession") error = "SOURCE_ACCESS_CHANGED";
        else if (schedule is not { Enabled: true } || schedule.Revision != revision) return JobResult.Defer(300);
        else if (error == "CONTINUOUS_SCOPE_CHANGED" && CrawlScheduleEndpoints.ReadTargets(schedule) is { } targets &&
                 targets.Contains(current.ListingUrl ?? schedule.ListingUrl, StringComparer.Ordinal))
            return JobResult.Defer(1);
        current.Status = "NeedsReview"; current.LastErrorCode = error; current.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return JobResult.Success();
    }
}
