using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// Recheck after waiting for the browser gate; a previous read may predate a
// pause, access change, lease expiry or a configuration change.
public static class DivarContinuousAuthorization
{
    public static async Task<bool> IsCurrentAsync(EllamDbContext db, IConfiguration config, JobLease lease, Guid sourceId,
        int sourceRevision, int accessRevision, int scheduleRevision, Guid? itemId, CancellationToken ct)
    {
        if (!config.GetValue("Crawl:ContinuousDivarEnabled", false) || !await DivarScheduledDiscovery.OwnsAsync(db, lease, ct)) return false;
        if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId && x.Status == SourceReviewStatus.Approved && x.Revision == sourceRevision, ct)) return false;
        if (!await db.SourceAccessSettings.AsNoTracking().AnyAsync(x => x.SourceId == sourceId && x.Mode == "BrowserSession" && x.Revision == accessRevision, ct)) return false;
        if (!await db.CrawlSchedules.AsNoTracking().AnyAsync(x => x.SourceId == sourceId && x.Enabled && x.ContinuousEnabled && x.Revision == scheduleRevision, ct)) return false;
        return itemId is null || await db.CrawlAdvertisementIndex.AsNoTracking().AnyAsync(x => x.Id == itemId && x.SourceId == sourceId && x.Status == "Pending" && x.JobId == lease.Id, ct);
    }
}
