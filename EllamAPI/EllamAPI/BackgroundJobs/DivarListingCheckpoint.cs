using System.Data;
using System.Text.RegularExpressions;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// Commits only a bounded visible observation. It is not a full-site crawl:
// no caller may infer that dynamic scrolling or pagination was exhausted.
public sealed class DivarListingCheckpoint(EllamDbContext db)
{
    public async Task<bool> CommitAsync(JobLease lease, Guid runId, Guid pageId, DivarListingObservation observation, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var ownsLease = await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct);
        if (!ownsLease) return false;
        var run = await db.CrawlRuns.SingleOrDefaultAsync(x => x.Id == runId && x.JobId == lease.Id, ct);
        if (run is null || run.Status is not ("Pending" or "Running")) return false;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == run.SourceId, ct);
        var page = await db.CrawlPages.SingleOrDefaultAsync(x => x.Id == pageId && x.RunId == run.Id && !x.Processed, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != run.SourceRevision ||
            access is null || access.Mode != "BrowserSession" || access.Revision != run.AccessRevision || page is null ||
            !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var origin) || origin.IdnHost != "divar.ir") return false;

        // All links are revalidated at the boundary, even when Python output
        // was parsed earlier. Never create out-of-scope frontier entries.
        var candidates = new List<string>();
        if (observation.Listings is null || observation.Advertisements is null || observation.Listings.Length + observation.Advertisements.Length > 200) return false;
        foreach (var (url, listing) in observation.Advertisements.Select(x => (x, false)).Concat(observation.Listings.Select(x => (x, true))))
        {
            if (!CrawlHandler.TryCanonical(url, source.BaseUrl, out var canonical) || canonical != url || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                parsed.Query.Length != 0 || parsed.Fragment.Length != 0 ||
                !Regex.IsMatch(parsed.AbsolutePath, listing ? @"\A/s/[^/]+(?:/[^/]+)*\z" : @"\A/v/[^/]+/[A-Za-z0-9_-]{1,80}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return false;
            // A listing at the depth limit cannot produce any child ads. Do
            // not consume the bounded page budget on that dead-end page.
            if (!listing || run.MaxPages == 0 || page.Depth + 1 < run.MaxDepth)
                candidates.Add(canonical);
        }
        var count = await db.CrawlPages.CountAsync(x => x.RunId == run.Id, ct);
        var candidateHashes = candidates.Select(CrawlHandler.Hash).Distinct(StringComparer.Ordinal).ToArray();
        var existing = await db.CrawlPages.AsNoTracking().Where(x => x.RunId == run.Id && candidateHashes.Contains(x.UrlHash)).Select(x => x.UrlHash).ToListAsync(ct);
        var hashes = existing.ToHashSet(StringComparer.Ordinal);
        foreach (var url in candidates)
        {
            if (run.MaxPages != 0 && page.Depth >= run.MaxDepth) break;
            if (run.MaxPages != 0 && count >= run.MaxPages) break;
            var hash = CrawlHandler.Hash(url);
            if (!hashes.Add(hash)) continue;
            db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = url, UrlHash = hash, Depth = page.Depth + 1 });
            count++;
        }
        page.Processed = true;
        run.ProcessedPages++;
        run.Status = "Running";
        // Until resumable scroll/pagination is implemented, even an uncapped
        // visible snapshot cannot establish exhaustive listing coverage.
        run.StopReason = "LISTING_COVERAGE_INCOMPLETE";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
