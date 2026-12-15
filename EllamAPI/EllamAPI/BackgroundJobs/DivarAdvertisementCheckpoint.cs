using System.Data;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// The job lock, all writes and the processed marker share one transaction.
public sealed class DivarAdvertisementCheckpoint(EllamDbContext db)
{
    public async Task<bool> CommitAsync(JobLease lease, Guid runId, Guid pageId, BrowserPreviewResult result, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct)) return false;
        var run = await db.CrawlRuns.SingleOrDefaultAsync(x => x.Id == runId && x.JobId == lease.Id, ct);
        var page = await db.CrawlPages.SingleOrDefaultAsync(x => x.RunId == runId && x.Id == pageId && !x.Processed, ct);
        if (run is null || page is null || run.Status is not ("Pending" or "Running") || page.Url != result.Observation.SourceUrl) return false;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == run.SourceId, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != run.SourceRevision ||
            access is null || access.Mode != "BrowserSession" || access.Revision != run.AccessRevision) return false;
        if (result.ContactState == "phone")
        {
            if (result.ContactResult is not { Status: "completed", Phones.Length: > 0 }) return false;
            var value = new DivarAdvertisementObservation(source.Id, source.Revision, access.Revision, page.Url, result.Observation.Title,
                null, result.ContactState, result.ContactResult.Phones, result.CategoryPath);
            AdvertisementPartyEvidence? evidence = result.Advertiser is { Kind: "person", Reason: "explicit_advertiser_type" } &&
                result.Advertiser.Evidence.SequenceEqual(new[] { "explicit_person_type" }) ? new("advertiser_type", "شخصی", null, null) : null;
            if (result.ProfessionalProfile is { BusinessName: not null } profile && result.Advertiser.Kind != "person" && result.Advertiser.Reason != "conflicting_evidence")
                evidence = new("divar_pro_profile", profile.ProfileUrl, "advertiser_name", profile.BusinessName, result.Location?.Address, result.Location?.Latitude, result.Location?.Longitude);
            var (saved, _) = await new DivarPreviewImporter(db).ImportAsync(value, evidence, ct);
            if (saved.Disposition != DivarAdvertisementDisposition.Saved || saved.AdvertisementId is null) return false;
        }
        else if (result.ContactState != "chat_only") return false;
        page.Processed = true; run.ProcessedPages++;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
    }
}
