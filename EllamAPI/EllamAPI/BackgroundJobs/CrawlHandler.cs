using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public sealed class CrawlHandler(EllamDbContext db, IDiscoveryPreview preview, IConfiguration? configuration = null, IDivarListingRunner? divarListing = null, IDivarAdRunner? divarAd = null) : IJobHandler
{
    public const string Kind = "source-crawl";
    // Applied to page and sitemap requests in the same run. LastFetchedAt is
    // persisted, so the interval remains effective after a worker restart.
    public static int RequestIntervalSeconds(IConfiguration? settings, string? host = null)
    {
        var fallback = settings?.GetValue<int?>("Crawl:RequestIntervalSeconds") ?? 3;
        var perHost = string.IsNullOrWhiteSpace(host) ? null : settings?.GetValue<int?>($"Crawl:HostIntervals:{host.ToLowerInvariant()}");
        var requested = Math.Clamp(perHost ?? fallback, 0, 300);
        // This is our conservative operational floor, not a published Divar quota.
        return host?.TrimEnd('.').Equals("divar.ir", StringComparison.OrdinalIgnoreCase) == true
            ? Math.Max(15, requested) : requested;
    }
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private async Task<bool> AccessMatches(CrawlRun run, CancellationToken ct)
        => (await db.SourceAccessSettings.AsNoTracking().Where(x => x.SourceId == run.SourceId).Select(x => (int?)x.Revision).SingleOrDefaultAsync(ct) ?? 0) == run.AccessRevision;

    public static bool TryCanonical(string url, string source, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(url) || url.Length > 1000 || !Uri.TryCreate(url, UriKind.Absolute, out var target) || !Uri.TryCreate(source, UriKind.Absolute, out var basis) || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || !string.IsNullOrEmpty(target.UserInfo) || !string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase)) return false;
        var path = target.AbsolutePath; var root = basis.AbsolutePath.TrimEnd('/');
        if (path.Contains("%2f", StringComparison.OrdinalIgnoreCase) || path.Contains("%5c", StringComparison.OrdinalIgnoreCase) || path.Contains("%25", StringComparison.OrdinalIgnoreCase) || (root.Length > 0 && path != root && !path.StartsWith(root + "/", StringComparison.Ordinal))) return false;
        canonical = new UriBuilder(target) { Fragment = "" }.Uri.AbsoluteUri;
        return canonical.Length <= 1000;
    }

    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken ct)
    {
        if (!Guid.TryParse(lease.Payload, out var runId)) return new(JobFailure.Permanent, "INVALID_RUN");
        var requiresReview = await db.Database.SqlQuery<Guid>($"SELECT RunId AS [Value] FROM DiscoveryPlans WHERE RunId={runId}").AnyAsync(ct);
        var checkpoints = 0;
        while (!ct.IsCancellationRequested)
        {
            // A committed page or sitemap batch is a safe resumption point. Give
            // other sources a turn even when this site's frontier is unbounded.
            if (checkpoints >= 10)
            {
                // Reconcile already-observed listing evidence in bounded batches;
                // an unbounded crawl may never reach the completion branch.
                db.ChangeTracker.Clear();
                await using var reconciliation = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await AcquireOrganizationCheckpointLock(ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var activeRun = await db.CrawlRuns.AsNoTracking().SingleAsync(x => x.Id == runId, ct);
                var activeSource = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == activeRun.SourceId, ct);
                if (activeRun.Status == "Running" && activeSource is { Status: SourceReviewStatus.Approved } && activeSource.Revision == activeRun.SourceRevision && await AccessMatches(activeRun, ct))
                    if (!requiresReview) await ApplyUnambiguousListingCategories(runId, activeSource.Id, ct, 100);
                await db.SaveChangesAsync(ct); await reconciliation.CommitAsync(ct);
                return JobResult.Yield();
            }
            db.ChangeTracker.Clear();
            var run = await db.CrawlRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId && x.JobId == lease.Id, ct);
            if (run is null) return new(JobFailure.Permanent, "RUN_NOT_FOUND");
            if (run.Status is "Completed" or "Stopped") return JobResult.Success();
            var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
            var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == run.SourceId, ct);
            // Disabled by default and not exposed by the crawl-start endpoint.
            // This bounded experimental browser path is still not exposed by
            // the start endpoint and is not an exhaustive crawl.
            if (access?.Mode == "BrowserSession" && configuration?.GetValue<bool>("Crawl:EnableExperimentalDivarListing") == true && divarListing is not null)
                return await ProcessDivarListing(lease, run, source, access, ct);
            if ((access?.Revision ?? 0) != run.AccessRevision || access?.Mode is not (null or "Public" or "BearerToken"))
            {
                await using var stopped = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var blocked = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
                blocked.Status = "Stopped"; blocked.StopReason = "SOURCE_ACCESS_CHANGED"; blocked.CompletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await stopped.CommitAsync(ct);
                return JobResult.Success();
            }
            var page = await db.CrawlPages.AsNoTracking().Where(x => x.RunId == runId && !x.Processed).OrderBy(x => x.Depth).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
            var sitemap = await db.CrawlSitemaps.AsNoTracking().Where(x => x.RunId == runId && !x.Completed)
                .OrderByDescending(x => x.Url.Contains("doctor") || x.Url.Contains("business") || x.Url.Contains("facility"))
                .ThenByDescending(x => x.Offset).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (sitemap is not null && access?.Mode == "BearerToken")
            {
                await using var stopped = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var blocked = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
                blocked.Status = "Stopped"; blocked.StopReason = "SOURCE_ACCESS_SITEMAP_UNSUPPORTED"; blocked.CompletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await stopped.CommitAsync(ct); return JobResult.Success();
            }
            // Alternate batches with HTML pages so a very large sitemap index
            // cannot indefinitely prevent already discovered pages being read.
            if (source is { Status: SourceReviewStatus.Approved } && source.Revision == run.SourceRevision && sitemap is not null && (page is null || checkpoints % 5 != 4))
            {
                if (!await ProcessSitemap(lease, run, source, sitemap, ct)) return JobResult.Success();
                checkpoints++;
                continue;
            }
            if (source is null || source.Status != SourceReviewStatus.Approved || source.Revision != run.SourceRevision || page is null)
            {
                await using var finish = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await AcquireOrganizationCheckpointLock(ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var tracked = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
                var finalSource = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
                if (tracked.FailedPages > 0) tracked.StopReason ??= "PAGE_COVERAGE_INCOMPLETE";
                tracked.Status = page is null && tracked.StopReason is null && finalSource is { Status: SourceReviewStatus.Approved } && finalSource.Revision == run.SourceRevision && await AccessMatches(run, ct) ? "Completed" : "Stopped";
                if (!requiresReview && tracked.Status == "Completed") await ApplyUnambiguousListingCategories(runId, source!.Id, ct);
                tracked.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await finish.CommitAsync(ct);
                return JobResult.Success();
            }
            if (run.LastFetchedAt is { } last)
            {
                var remaining = last.AddSeconds(RequestIntervalSeconds(configuration, new Uri(source.BaseUrl).IdnHost)) - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            }
            if (configuration is not null)
                await DomainRequestThrottle.WaitAsync(db, new Uri(source.BaseUrl).IdnHost, TimeSpan.FromSeconds(RequestIntervalSeconds(configuration, new Uri(source.BaseUrl).IdnHost)), ct);
            // Persist the request start before accessing the network; restarts preserve the delay.
            SourceAccessCredential? credential = null;
            await using (var begin = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
            {
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var current = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
                if (current is null || current.Status != SourceReviewStatus.Approved || current.Revision != run.SourceRevision) { await begin.RollbackAsync(ct); continue; }
                var tracked = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
                if (!await AccessMatches(run, ct)) { tracked.Status = "Stopped"; tracked.StopReason = "SOURCE_ACCESS_CHANGED"; tracked.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await begin.CommitAsync(ct); return JobResult.Success(); }
                try { credential = await new SourceAccessStore(db).GetCredentialAsync(source.Id, ct); }
                catch (Exception ex) when (ex is InvalidOperationException or CryptographicException or PlatformNotSupportedException) { tracked.Status = "Stopped"; tracked.StopReason = "SOURCE_ACCESS_INVALID"; tracked.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await begin.CommitAsync(ct); return JobResult.Success(); }
                if (credential is null || credential.Revision != run.AccessRevision) { tracked.Status = "Stopped"; tracked.StopReason = "SOURCE_ACCESS_CHANGED"; tracked.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await begin.CommitAsync(ct); return JobResult.Success(); }
                tracked.Status = "Running"; tracked.LastFetchedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await begin.CommitAsync(ct);
            }
            var profiles = await db.WebsiteProfileVersions.AsNoTracking().Where(x => x.SourceId == source.Id && x.IsActive).ToListAsync(ct);
            // Only observations from this source revision may select a typed
            // profile; unknown or stale pages use the ambiguity-safe fallback.
            var observedType = await (from indexedPage in db.IndexedSourcePages.AsNoTracking()
                join observedRun in db.CrawlRuns.AsNoTracking() on indexedPage.LastRunId equals observedRun.Id
                where indexedPage.SourceId == source.Id && indexedPage.UrlHash == page.UrlHash && observedRun.SourceId == source.Id && observedRun.SourceRevision == source.Revision
                select indexedPage.PageType).SingleOrDefaultAsync(ct);
            var profile = WebsiteProfileScope.Select(profiles, source, page.Url, observedType);
            var applicable = profile is not null && WebsiteProfileExecutor.Execute(profile, source, page.Url, []).Applicable;
            var reprocess = lease.IdempotencyKey.StartsWith("profile:", StringComparison.Ordinal);
            var parts = reprocess ? lease.IdempotencyKey.Split(':') : [];
            var reprocessProfile = reprocess && parts.Length == 3 && Guid.TryParseExact(parts[1], "N", out var requestedProfile) ? requestedProfile : Guid.Empty;
            if (reprocess && (!applicable || profile!.Id != reprocessProfile))
            {
                await using var stopped = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var invalidRun = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
                invalidRun.Status = "Stopped"; invalidRun.StopReason = "PROFILE_REVOKED"; invalidRun.CompletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await stopped.CommitAsync(ct);
                return JobResult.Success();
            }
            PreviewObservation? result = null; bool stop = false; string? stopReason = null;
            try { result = credential!.Mode == "BearerToken" ? await preview.FetchForAuthenticatedCrawl(page.Url, new Uri(source.BaseUrl).IdnHost, run.MaxPages == 0, credential.Token!, applicable ? profile!.RulesJson : null, ct) : applicable ? await preview.FetchForProfile(page.Url, new Uri(source.BaseUrl).IdnHost, run.MaxPages == 0, profile!.RulesJson, ct) : run.MaxPages == 0 ? await preview.FetchForCrawl(page.Url, new Uri(source.BaseUrl).IdnHost, ct) : await preview.Fetch(page.Url, new Uri(source.BaseUrl).IdnHost, ct); }
            catch (DiscoveryPreviewException ex)
            {
                var status = ex.HttpStatus;
                if (status == 401 || ex.Message.Contains("HTTP 401")) stopReason = "SOURCE_AUTH_EXPIRED";
                else if (status == 403 || ex.Message.Contains("HTTP 403")) stopReason = "HTTP_403";
                else if (ex.FailureCode == "SOURCE_RETRY_AFTER" && status == 503) stopReason = "HTTP_503";
                else if (status == 429 || ex.Message.Contains("HTTP 429")) stopReason = "HTTP_429";
                else if (credential!.Mode == "BearerToken")
                {
                    // Retry transient failures through the persistent job queue;
                    // the current frontier entry has not been marked processed.
                    if (status is >= 500 and <= 599 || ex.FailureCode is "SOURCE_FETCH_TIMEOUT" or "SOURCE_FETCH_DNS" or "SOURCE_FETCH_NETWORK")
                        return new(JobFailure.Retryable, status is >= 500 and <= 599 ? $"HTTP_{status}" : ex.FailureCode!);
                    stopReason = status is >= 100 and <= 599 ? $"HTTP_{status}" : ex.FailureCode ?? "SOURCE_ACCESS_FETCH_FAILED";
                }
                stop = stopReason is not null;
            }
            catch (NotSupportedException) { return new(JobFailure.Permanent, "AUTH_FETCH_UNSUPPORTED"); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return new(JobFailure.Retryable, "FETCH_UNAVAILABLE"); }
            var importedCategories = new HashSet<Guid>();
            // Category paths are idempotent and committed one at a time. Holding the
            // lease lock for an entire directory page can starve its heartbeat.
            foreach (var path in (result?.CategoryPaths ?? []).Take(500))
            {
                db.ChangeTracker.Clear();
                await using var categoryTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var categorySource = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
                if (categorySource is null || categorySource.Status != SourceReviewStatus.Approved || categorySource.Revision != run.SourceRevision || !await AccessMatches(run, ct)) { await categoryTransaction.RollbackAsync(ct); break; }
                try {
                    var importer = new SourceCategoryImporter(db);
                    var imported = await importer.ImportPathAsync(source.Id, page.Url, path.Select(x => new DiscoveredCategorySegment(x.Name, x.Url)).ToArray(), ct);
                    if (result!.IsBusinessDetail && imported is Guid id) importedCategories.Add(id);
                    await categoryTransaction.CommitAsync(ct);
                }
                catch (ArgumentException) { await categoryTransaction.RollbackAsync(ct); }
            }
            db.ChangeTracker.Clear();
            // A business with conflicting category paths must not be assigned the
            // last path merely because it happened to be processed last.
            Guid? categoryId = importedCategories.Count == 1 ? importedCategories.Single() : null;
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await AcquireOrganizationCheckpointLock(ct);
            if (!await OwnsLease(lease, ct)) return JobResult.Success();
            var checkedSource = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
            var trackedRun = await db.CrawlRuns.SingleAsync(x => x.Id == runId, ct);
            if (checkedSource is null || checkedSource.Status != SourceReviewStatus.Approved || checkedSource.Revision != run.SourceRevision) { trackedRun.Status = "Stopped"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); return JobResult.Success(); }
            if (!await AccessMatches(run, ct)) { trackedRun.Status = "Stopped"; trackedRun.StopReason = "SOURCE_ACCESS_CHANGED"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); return JobResult.Success(); }
            var trackedPage = await db.CrawlPages.SingleAsync(x => x.Id == page.Id, ct);
            if (trackedPage.Processed) { await transaction.CommitAsync(ct); continue; }
            if (reprocess && !await db.WebsiteProfileVersions.AsNoTracking().AnyAsync(x => x.Id == reprocessProfile && x.IsActive && x.SourceId == source.Id && x.SourceRevision == checkedSource.Revision && x.ApprovedAt != null && x.ApprovedBy != null, ct))
            {
                trackedRun.Status = "Stopped"; trackedRun.StopReason = "PROFILE_REVOKED"; trackedRun.CompletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
                return JobResult.Success();
            }
            // Protected non-HTML or inaccessible responses are not successful
            // page observations: retain the page for a later supported adapter.
            if (stopReason == "SOURCE_AUTH_EXPIRED" || credential!.Mode == "BearerToken" && result is null) { trackedRun.Status = "Stopped"; trackedRun.StopReason = stopReason ?? "SOURCE_ACCESS_FETCH_FAILED"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); return JobResult.Success(); }
            trackedPage.Processed = true; trackedRun.ProcessedPages++;
            if (result is null) { trackedRun.FailedPages++; if (stop) { trackedRun.Status = "Stopped"; trackedRun.StopReason = stopReason; trackedRun.CompletedAt = DateTimeOffset.UtcNow; } }
            else
            {
                // The profile can be revoked while the network request is in flight.
                // Recheck it under the checkpoint transaction before accepting results.
                if (applicable && profile is not null && await db.WebsiteProfileVersions.AsNoTracking().AnyAsync(x => x.Id == profile.Id && x.IsActive && x.SourceRevision == checkedSource.Revision && x.ApprovedAt != null && x.ApprovedBy != null, ct))
                {
                    var execution = WebsiteProfileExecutor.Execute(profile, checkedSource, page.Url, result.ProfileJsonDocuments ?? []);
                    if (execution.Applicable && WebsiteProfileExecutor.HasSpecificPageScope(profile, page.Url))
                        result = ProfileBusinessMapper.Apply(result, execution);
                    else result = result with { ProfileLinkValues = null };
                }
                else result = result with { ProfileLinkValues = null };
                if (categoryId is Guid resolvedCategory)
                {
                    var label = await db.BusinessCategories.AsNoTracking().Where(x => x.Id == resolvedCategory).Select(x => x.Name).SingleOrDefaultAsync(ct);
                    if (label is null) categoryId = null;
                    else if (string.IsNullOrWhiteSpace(result.Category)) result = result with { Category = label };
                    else if (!string.Equals(result.Category.Trim(), label, StringComparison.Ordinal)) categoryId = null;
                }
                var indexed = await db.IndexedSourcePages.SingleOrDefaultAsync(x => x.SourceId == source.Id && x.UrlHash == page.UrlHash, ct);
                var observedAt = DateTimeOffset.UtcNow;
                if (indexed is null)
                {
                    indexed = new IndexedSourcePage { SourceId = source.Id, Url = page.Url, UrlHash = page.UrlHash, FirstObservedAt = observedAt };
                    db.IndexedSourcePages.Add(indexed);
                }
                indexed.PublicObservationJson = credential!.Mode == "Public" && result.SourceUrl == page.Url ? StoredPages.Serialize(result) : null;
                indexed.LastRunId = runId;
                indexed.LastObservedAt = observedAt;
                indexed.HttpStatus = result.HttpStatus;
                indexed.ContentType = result.ContentType;
                indexed.Title = string.IsNullOrWhiteSpace(result.Title) ? null : result.Title.Trim()[..Math.Min(result.Title.Trim().Length, 500)];
                indexed.PageType = result.IsBusinessDetail ? "BusinessDetail" : (result.CategoryListingLinks?.Length ?? 0) > 0 ? "Listing" : (result.CategoryPaths?.Length ?? 0) > 0 ? "Category" : null;
                await SiteStructureEnqueue.TryEnqueueAsync(db, runId, source, page.Url, ct);
                if (result.IsBusinessDetail && !string.IsNullOrWhiteSpace(result.BusinessName))
                {
                    var name = result.BusinessName.Trim();
                    var businessUrl = result.BusinessIdentityUrl is not null && TryCanonical(result.BusinessIdentityUrl, source.BaseUrl, out var identityUrl) ? identityUrl : page.Url;
                    var existingBusiness = requiresReview ? null : await FindSourceOrganization(source.Id, businessUrl, ct);
                    if (requiresReview)
                    {
                        if (DiscoveryOrganizationEnrichment.Create(name, businessUrl, source.Id, result, categoryId) is { } candidate)
                        {
                            var hash = Hash(businessUrl);
                            var payload = CandidateEvidence.Serialize(candidate, result, page.Url);
                            trackedRun.FoundBusinesses += await db.Database.ExecuteSqlInterpolatedAsync($"""
                                INSERT INTO DiscoveryCandidates (Id,RunId,UrlHash,Payload)
                                SELECT {candidate.Id},{runId},{hash},{payload}
                                WHERE NOT EXISTS (SELECT 1 FROM DiscoveryCandidates WITH (UPDLOCK,HOLDLOCK)
                                    WHERE RunId={runId} AND UrlHash={hash})
                                """, ct);
                        }
                    }
                    else if (existingBusiness is not null)
                    {
                        DiscoveryOrganizationEnrichment.FillMissing(existingBusiness, result, categoryId);
                        existingBusiness.SourceObservedAt = observedAt;
                    }
                    else if (DiscoveryOrganizationEnrichment.Create(name, businessUrl, source.Id, result, categoryId) is { } discovered)
                    {
                        discovered.SourceObservedAt = observedAt;
                        existingBusiness = discovered;
                        db.Organizations.Add(existingBusiness);
                        trackedRun.FoundBusinesses++;
                    }
                    if (existingBusiness is not null)
                    {
                        await ReconcileListingCategory(trackedPage, source.Id, existingBusiness, ct);
                        await OrganizationPhoneObservations.Record(db, existingBusiness, result.Phones, source.Id, page.Url, ct);
                        // Bound provider cost per run, even for an unbounded crawl. Job keys are
                        // deterministic and enqueued atomically with the page checkpoint.
                        var policy = await db.BusinessAiAutomationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == source.Id, ct);
                        var prefix = $"{runId:N}:";
                        if (policy is { Enabled: true } && (policy.Provider is "Ollama" or "OpenAICompatible" || policy.Provider == "OpenAI" && policy.ExternalTransferAuthorized) &&
                            await db.QueuedJobs.CountAsync(x => x.Kind == BusinessAiHandler.Kind && x.IdempotencyKey.StartsWith(prefix), ct) < 20)
                        {
                            var snapshot = new BusinessAiAutomationSnapshot(source.Id, run.SourceRevision, policy.Revision, policy.Provider, policy.Model, policy.ExternalTransferAuthorized);
                            var payload = JsonSerializer.Serialize(new BusinessAiJob(existingBusiness.Id, businessUrl, snapshot));
                            await new SqlJobQueue(db).EnqueueAsync(BusinessAiHandler.Kind, prefix + existingBusiness.Id.ToString("N"), payload, DateTimeOffset.UtcNow, ct);
                        }
                    }
                }
                if (run.MaxPages == 0 || page.Depth < run.MaxDepth)
                {
                    // Full crawls must not load the entire growing frontier for every page.
                    var candidates = SelectFrontier(result, source.BaseUrl, new HashSet<string>(), int.MaxValue, true);
                    var hashes = candidates.Select(Hash).ToArray();
                    var pages = new List<CrawlPage>();
                    foreach (var batch in hashes.Chunk(500))
                        pages.AddRange(await db.CrawlPages.Where(x => x.RunId == runId && batch.Contains(x.UrlHash)).ToListAsync(ct));
                    var existing = pages.Select(x => x.UrlHash).ToHashSet(StringComparer.Ordinal);
                    // Reserve budget for detail pages and category paths, and cap
                    // expansion per page so a large directory cannot consume the
                    // entire run budget at the root.
                    var budget = run.MaxPages == 0 ? int.MaxValue : Math.Max(0, run.MaxPages - await db.CrawlPages.CountAsync(x => x.RunId == runId, ct));
                    foreach (var target in SelectFrontier(result, source.BaseUrl, existing, budget, run.MaxPages == 0))
                    {
                        var added = new CrawlPage { RunId = runId, Url = target, UrlHash = Hash(target), Depth = page.Depth + 1 };
                        db.CrawlPages.Add(added); pages.Add(added);
                    }
                    if (!requiresReview) await CaptureListingCategory(result, source, page.Url, pages, ct);
                }
                // Structured observations are untrusted evidence, not approved CRM
                // records. Commit them with the page checkpoint under the same lease.
                foreach (var entity in (result.StructuredEntities ?? []).Take(8))
                {
                    if (entity is null || entity.EntityType is not ("organization" or "product" or "service")) continue;
                    var input = new ExtractedEntityInput(source.Id, run.SourceRevision, page.Url, entity.EntityType, entity.SourceEntityKey, entity.Fields);
                    if (ExtractedEntityValidation.IsValid(input)) await new ExtractedEntityStore(db).StoreAsync(input, ct);
                }
            }
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
            if (stop) return JobResult.Success();
            checkpoints++;
        }
        ct.ThrowIfCancellationRequested();
        return JobResult.Success();
    }

    private async Task<bool> OwnsLease(JobLease lease, CancellationToken ct) =>
        await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct);

    private async Task<JobResult> ProcessDivarListing(JobLease lease, CrawlRun run, DiscoverySource? source, SourceAccessSetting access, CancellationToken ct)
    {
        if (source is not { Status: SourceReviewStatus.Approved } || source.Revision != run.SourceRevision || access.Revision != run.AccessRevision ||
            !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var origin) || origin.Scheme != Uri.UriSchemeHttps || origin.IdnHost != "divar.ir")
            return await StopDivar(lease, run.Id, "SOURCE_ACCESS_CHANGED", ct);
        var page = await db.CrawlPages.AsNoTracking().Where(x => x.RunId == run.Id && !x.Processed).OrderBy(x => x.Depth).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (page is null) return await StopDivar(lease, run.Id, "LISTING_COVERAGE_INCOMPLETE", ct);
        if (!TryCanonical(page.Url, source.BaseUrl, out var canonical) || canonical != page.Url)
            return await StopDivar(lease, run.Id, "DIVAR_PAGE_WORKER_UNAVAILABLE", ct);
        var uri = new Uri(page.Url);
        var listingPage = Regex.IsMatch(uri.AbsolutePath, @"\A/s/[^/]+(?:/[^/]+)*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        var adPage = Regex.IsMatch(uri.AbsolutePath, @"\A/v/[^/]+/[A-Za-z0-9_-]{1,80}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if ((!listingPage && !adPage) || uri.Query.Length != 0 || uri.Fragment.Length != 0 || adPage && divarAd is null)
            return await StopDivar(lease, run.Id, "DIVAR_PAGE_WORKER_UNAVAILABLE", ct);
        await DomainRequestThrottle.WaitAsync(db, "divar.ir", TimeSpan.FromSeconds(RequestIntervalSeconds(configuration, "divar.ir")), ct);
        await using (var begin = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            if (!await OwnsLease(lease, ct)) return JobResult.Success();
            var current = await db.CrawlRuns.SingleAsync(x => x.Id == run.Id, ct);
            var checkedSource = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
            if (current.Status is not ("Pending" or "Running")) return JobResult.Success();
            if (checkedSource is not { Status: SourceReviewStatus.Approved } || checkedSource.Revision != run.SourceRevision || !await AccessMatches(run, ct))
            {
                current.Status = "Stopped"; current.StopReason = "SOURCE_ACCESS_CHANGED"; current.CompletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct); await begin.CommitAsync(ct); return JobResult.Success();
            }
            current.Status = "Running"; current.LastFetchedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await begin.CommitAsync(ct);
        }
        if (adPage) return await ProcessDivarAd(lease, run, page, ct);
        var (observation, error) = await divarListing!.Observe(run.SourceId, page.Url, ct);
        if (observation is null)
        {
            if (error is "LISTING_ACCESS_CHALLENGE" or "LISTING_ACCESS_DENIED" or "LISTING_RATE_LIMITED" or "LISTING_AUTH_REQUIRED" or
                "LISTING_REQUEST_BUDGET_EXHAUSTED" or "LISTING_BUDGET_CLOCK_ROLLBACK" or "LISTING_BUDGET_STORAGE_FAILED")
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
            return await StopDivar(lease, run.Id, error ?? "LISTING_PROCESS_ERROR", ct);
        }
        db.ChangeTracker.Clear();
        if (!await new DivarListingCheckpoint(db).CommitAsync(lease, run.Id, page.Id, observation, ct))
            return await StopDivar(lease, run.Id, "LISTING_CHECKPOINT_REJECTED", ct);
        return JobResult.Yield();
    }

    private async Task<JobResult> ProcessDivarAd(JobLease lease, CrawlRun run, CrawlPage page, CancellationToken ct)
    {
        var quota = await DivarContactThrottle.TryAcquireAsync(db, configuration!, ct);
        // A short remaining interval is normal pacing between ads, not a
        // daily quota exhaustion. Keep the queue lease alive while waiting;
        // cancellation or an administrative change must prevent the request.
        while (!quota.Allowed && quota.RetryAfter > TimeSpan.Zero && quota.RetryAfter <= TimeSpan.FromMinutes(5))
        {
            await Task.Delay(quota.RetryAfter + TimeSpan.FromMilliseconds(100), ct);
            db.ChangeTracker.Clear();
            var sourceChanged = false;
            await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
            {
                if (!await OwnsLease(lease, ct)) return JobResult.Success();
                var currentRun = await db.CrawlRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.Id, ct);
                var currentSource = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == run.SourceId, ct);
                if (currentRun?.Status != "Running") return JobResult.Success();
                sourceChanged = currentSource is not { Status: SourceReviewStatus.Approved } ||
                    currentSource.Revision != run.SourceRevision || !await AccessMatches(run, ct);
                await tx.CommitAsync(ct);
            }
            if (sourceChanged) return await StopDivar(lease, run.Id, "SOURCE_ACCESS_CHANGED", ct);
            quota = await DivarContactThrottle.TryAcquireAsync(db, configuration!, ct);
        }
        if (!quota.Allowed) return await StopDivar(lease, run.Id, "DIVAR_CONTACT_BUDGET_EXHAUSTED", ct);
        BrowserPreviewResult? observation;
        try { observation = await divarAd!.Observe(run.SourceId, page.Url, ct); }
        catch (BrowserPreviewFailure failure)
        {
            if (failure.Code is "BROWSER_RATE_LIMITED" or "BROWSER_ACCESS_DENIED" or "BROWSER_AUTH_REQUIRED" or "BROWSER_ACCESS_CHALLENGE" or "BROWSER_REQUEST_BUDGET_EXHAUSTED" or
                "BROWSER_BUDGET_CLOCK_ROLLBACK" or "BROWSER_BUDGET_STORAGE_FAILED")
            {
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
                await DivarContactThrottle.DeferAsync(db, ct);
            }
            return await StopDivar(lease, run.Id, failure.Code, ct);
        }
        if (observation is null) return await StopDivar(lease, run.Id, "DIVAR_AD_FETCH_FAILED", ct);
        if (observation.ContactState == "unavailable")
        {
            var error = observation.ContactResult?.ErrorCode;
            if (error is "CONTACT_RATE_LIMITED" or "CONTACT_ACCESS_DENIED")
            {
                await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
                await DivarContactThrottle.DeferAsync(db, ct);
            }
            return await StopDivar(lease, run.Id, error ?? "DIVAR_CONTACT_UNAVAILABLE", ct);
        }
        db.ChangeTracker.Clear();
        if (!await new DivarAdvertisementCheckpoint(db).CommitAsync(lease, run.Id, page.Id, observation, ct))
            return await StopDivar(lease, run.Id, "DIVAR_AD_CHECKPOINT_REJECTED", ct);
        return JobResult.Yield();
    }

    private async Task<JobResult> StopDivar(JobLease lease, Guid runId, string reason, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await OwnsLease(lease, ct)) return JobResult.Success();
        var run = await db.CrawlRuns.SingleOrDefaultAsync(x => x.Id == runId && x.JobId == lease.Id, ct);
        if (run is null || run.Status is not ("Pending" or "Running")) return JobResult.Success();
        run.Status = "Stopped"; run.StopReason = reason; run.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return JobResult.Success();
    }

    private async Task<bool> ProcessSitemap(JobLease lease, CrawlRun run, DiscoverySource source, CrawlSitemap sitemap, CancellationToken ct)
    {
        if (run.LastFetchedAt is { } last)
        {
            var remaining = last.AddSeconds(RequestIntervalSeconds(configuration, new Uri(source.BaseUrl).IdnHost)) - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
        }
        if (configuration is not null)
            await DomainRequestThrottle.WaitAsync(db, new Uri(source.BaseUrl).IdnHost, TimeSpan.FromSeconds(RequestIntervalSeconds(configuration, new Uri(source.BaseUrl).IdnHost)), ct);
        await using (var begin = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            if (!await OwnsLease(lease, ct)) return false;
            var current = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
            if (current is null || current.Status != SourceReviewStatus.Approved || current.Revision != run.SourceRevision || !await AccessMatches(run, ct)) { await begin.RollbackAsync(ct); return true; }
            var startingRun = await db.CrawlRuns.SingleAsync(x => x.Id == run.Id, ct);
            startingRun.Status = "Running"; startingRun.LastFetchedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct); await begin.CommitAsync(ct);
        }
        SitemapBatch? batch = null; string? failure = null;
        var maxBytes = Math.Clamp(configuration?.GetValue<int?>("Crawl:SitemapMaxDocumentBytes") ?? 10_000_000, 1024, 50_000_000);
        var maxSitemaps = Math.Clamp(configuration?.GetValue<int?>("Crawl:SitemapMaxDocuments") ?? 10000, 1, 1_000_000);
        try { batch = await preview.FetchSitemapBatch(sitemap.Url, new Uri(source.BaseUrl).IdnHost, sitemap.Offset, sitemap.DocumentSha256, 200, maxBytes, ct); }
        catch (DiscoveryPreviewException ex) { failure = ex.HttpStatus is 429 or 503 ? $"SITEMAP_HTTP_{ex.HttpStatus}" : ex.Message; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or NotSupportedException) { failure = "SITEMAP_FETCH_UNAVAILABLE"; }
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await OwnsLease(lease, ct)) return false;
        var checkedSource = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
        var trackedRun = await db.CrawlRuns.SingleAsync(x => x.Id == run.Id, ct);
        if (checkedSource is null || checkedSource.Status != SourceReviewStatus.Approved || checkedSource.Revision != run.SourceRevision || !await AccessMatches(run, ct))
        { trackedRun.Status = "Stopped"; trackedRun.StopReason = "SOURCE_CHANGED"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return false; }
        var tracked = await db.CrawlSitemaps.SingleAsync(x => x.Id == sitemap.Id, ct);
        if (tracked.Completed || tracked.Offset != sitemap.Offset || tracked.DocumentSha256 != sitemap.DocumentSha256) { await tx.CommitAsync(ct); return true; }
        if (failure is not null || batch is null)
        {
            if (sitemap.OptionalProbe && IsMissingOptionalSitemap(failure)) { tracked.Completed = true; trackedRun.StopReason = "SITEMAP_COVERAGE_INCOMPLETE"; }
            else { trackedRun.Status = "Stopped"; trackedRun.StopReason = failure ?? "SITEMAP_INVALID"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; }
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return trackedRun.Status != "Stopped";
        }
        if (batch.Sha256.Length != 64 || !batch.Sha256.All(Uri.IsHexDigit) || sitemap.DocumentSha256 is not null && !string.Equals(sitemap.DocumentSha256, batch.Sha256, StringComparison.OrdinalIgnoreCase) || batch.NextOffset is int next && next <= sitemap.Offset)
        { trackedRun.Status = "Stopped"; trackedRun.StopReason = "SITEMAP_CHANGED_OR_INVALID"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return false; }
        var targets = batch.Urls.Select(x => TryCanonical(x, source.BaseUrl, out var u) ? u : null).Where(x => x is not null).Select(x => x!).Distinct(StringComparer.Ordinal).ToArray();
        var hashes = targets.Select(Hash).ToArray();
        if (batch.Kind == "sitemapindex")
        {
            var existing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in hashes.Chunk(500)) foreach (var hash in await db.CrawlSitemaps.Where(x => x.RunId == run.Id && group.Contains(x.UrlHash)).Select(x => x.UrlHash).ToListAsync(ct)) existing.Add(hash);
            var newUrls = targets.Where(x => !existing.Contains(Hash(x))).ToArray();
            var count = await db.CrawlSitemaps.CountAsync(x => x.RunId == run.Id, ct);
            if (count + newUrls.Length > maxSitemaps)
            { trackedRun.Status = "Stopped"; trackedRun.StopReason = "SITEMAP_DOCUMENT_LIMIT"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return false; }
            foreach (var url in newUrls) db.CrawlSitemaps.Add(new CrawlSitemap { RunId = run.Id, Url = url, UrlHash = Hash(url), OptionalProbe = sitemap.OptionalProbe });
        }
        else if (batch.Kind == "urlset")
        {
            var existing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in hashes.Chunk(500)) foreach (var hash in await db.CrawlPages.Where(x => x.RunId == run.Id && group.Contains(x.UrlHash)).Select(x => x.UrlHash).ToListAsync(ct)) existing.Add(hash);
            foreach (var url in targets.Where(x => !existing.Contains(Hash(x)))) db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = url, UrlHash = Hash(url), Depth = 0 });
        }
        else { trackedRun.Status = "Stopped"; trackedRun.StopReason = "SITEMAP_INVALID"; trackedRun.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return false; }
        tracked.DocumentSha256 = batch.Sha256; tracked.Offset = batch.NextOffset ?? tracked.Offset; tracked.Completed = batch.NextOffset is null;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
    }

    public static bool IsMissingOptionalSitemap(string? failure) => failure is
        "SITEMAP_HTTP_301" or "SITEMAP_HTTP_302" or "SITEMAP_HTTP_303" or "SITEMAP_HTTP_307" or "SITEMAP_HTTP_308" or "SITEMAP_HTTP_404"
        or "SITEMAP_INVALID_OR_UNAVAILABLE" or "SITEMAP_FETCH_UNAVAILABLE";

    public static IReadOnlyList<string> SelectFrontier(PreviewObservation result, string source, IReadOnlySet<string> existingHashes, int budget, bool fullCrawl = false)
    {
        var links = (result.CategoryListingLinks ?? []).Select(x => x.Url).Concat((result.Links ?? []).Select(x => x.Url)).ToArray();
        var categoryPaths = (result.CategoryPaths ?? []).SelectMany(x => x).Select(x => x.Url).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!);
        var seen = existingHashes.ToHashSet(StringComparer.Ordinal);
        var selected = new List<string>();
        void Add(IEnumerable<string> candidates, int quota)
        {
            var added = 0;
            foreach (var candidate in candidates)
            {
                if (added >= quota || selected.Count >= budget) break;
                if (!TryCanonical(candidate, source, out var canonical) || !seen.Add(Hash(canonical))) continue;
                selected.Add(canonical); added++;
            }
        }
        // Apply quotas after validation and deduplication: repeated global menu
        // links must not consume the budget reserved for real advertisements.
        // These values come only from an approved, still-current profile; each
        // URL is checked again by Add before it enters the persistent frontier.
        var profiled = result.ProfileLinkValues;
        if (profiled is not null && profiled.TryGetValue("detail_link", out var details)) Add(details.Select(x => x.Url), fullCrawl ? int.MaxValue : 20);
        if (profiled is not null && profiled.TryGetValue("category_link", out var categories)) Add(categories.Select(x => x.Url), fullCrawl ? int.MaxValue : 20);
        Add(links.Where(LikelyDetail), fullCrawl ? int.MaxValue : 20);
        Add(categoryPaths.Concat(links.Where(LikelyDirectory)), fullCrawl ? int.MaxValue : 20);
        Add(links.Where(x => !LikelyDetail(x) && !LikelyDirectory(x)), fullCrawl ? int.MaxValue : 10);
        return selected;
    }

    private static bool LikelyDetail(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var value)) return false;
        var path = value.AbsolutePath;
        return value.IdnHost.ToLowerInvariant() switch {
            "iran-tejarat.com" => Regex.IsMatch(path, @"^/Ads\d+/\d+\.html$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "asnafyab.ir" => long.TryParse(path.Trim('/'), out _),
            "balad.ir" or "behtarino.com" => path.StartsWith("/p/", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static bool LikelyDirectory(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var value)) return false;
        var path = value.AbsolutePath;
        return value.IdnHost.ToLowerInvariant() switch {
            "iran-tejarat.com" => Regex.IsMatch(path, @"^/(?:Cat\d+/\d+|Ads\d+/Sub\d+)\.html$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            "asnafyab.ir" => path.StartsWith("/job/list/", StringComparison.OrdinalIgnoreCase),
            "balad.ir" => path.Contains("/cat-", StringComparison.OrdinalIgnoreCase),
            "behtarino.com" => path.StartsWith("/r/", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private async Task CaptureListingCategory(PreviewObservation result, DiscoverySource source, string listingUrl, List<CrawlPage> pages, CancellationToken ct)
    {
        if (!Uri.TryCreate(listingUrl, UriKind.Absolute, out var listing) || listing.IdnHost != "asnafyab.ir" || !Regex.IsMatch(listing.AbsolutePath, @"^/job/list/\d+/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return;
        var categoryUrl = new UriBuilder(listing) { Query = "", Fragment = "" }.Uri.AbsoluteUri.TrimEnd('/');
        var matched = (await db.SourceCategories.AsNoTracking().Where(x => x.SourceId == source.Id && x.CategoryUrl != null).ToListAsync(ct))
            .Where(x => string.Equals(x.CategoryUrl!.TrimEnd('/'), categoryUrl, StringComparison.Ordinal)).Select(x => x.Id).Distinct().Take(2).ToArray();
        if (matched.Length != 1) return;
        var pageByHash = pages.ToDictionary(x => x.UrlHash, StringComparer.Ordinal);
        foreach (var link in (result.CategoryListingLinks ?? []).Take(100))
        {
            if (!TryCanonical(link.Url, source.BaseUrl, out var url) || !LikelyDetail(url) || !pageByHash.TryGetValue(Hash(url), out var candidate)) continue;
            if (candidate.CategoryAmbiguous) { if (candidate.Processed) await ReconcileListingCategory(candidate, source.Id, null, ct); continue; }
            if (candidate.SourceCategoryId is null) candidate.SourceCategoryId = matched[0];
            else if (candidate.SourceCategoryId != matched[0]) { candidate.SourceCategoryId = null; candidate.CategoryAmbiguous = true; }
            if (candidate.Processed) await ReconcileListingCategory(candidate, source.Id, null, ct);
        }
    }

    private async Task ReconcileListingCategory(CrawlPage page, Guid sourceId, Organization? item, CancellationToken ct)
    {
        item ??= await FindSourceOrganization(sourceId, page.Url, ct);
        if (item is null) return;
        if (page.CategoryAmbiguous)
        {
            if (item.AutoCategorySourceId is not Guid previousId) return;
            var previous = await db.SourceCategories.AsNoTracking().SingleOrDefaultAsync(x => x.Id == previousId && x.SourceId == sourceId, ct);
            if (previous is not null && item.CategoryId == previous.CategoryId && item.Category == previous.Name) { item.CategoryId = null; item.Category = ""; }
            item.AutoCategorySourceId = null;
            return;
        }
        if (page.SourceCategoryId is not Guid categorySourceId || item.CategoryId is not null || !string.IsNullOrWhiteSpace(item.Category)) return;
        var category = await db.SourceCategories.AsNoTracking().SingleOrDefaultAsync(x => x.Id == categorySourceId && x.SourceId == sourceId, ct);
        if (category is null) return;
        item.CategoryId = category.CategoryId; item.Category = category.Name; item.AutoCategorySourceId = category.Id;
    }

    private async Task ApplyUnambiguousListingCategories(Guid runId, Guid sourceId, CancellationToken ct, int limit = int.MaxValue)
    {
        var candidates = await (from page in db.CrawlPages
            join category in db.SourceCategories on page.SourceCategoryId equals category.Id
            join item in db.Organizations on page.Url equals item.SourceUrl
            where page.RunId == runId && page.Processed && !page.CategoryAmbiguous && category.SourceId == sourceId && item.MergedIntoOrganizationId == null
                && item.SourceId == sourceId && item.CategoryId == null && (item.Category == null || item.Category == "")
            select new { Item = item, category.Id, category.CategoryId, category.Name }).Take(limit).ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            candidate.Item.CategoryId = candidate.CategoryId;
            candidate.Item.Category = candidate.Name;
            candidate.Item.AutoCategorySourceId = candidate.Id;
        }
    }

    public static Task<int> AcquireOrganizationCheckpointLock(EllamDbContext context, CancellationToken ct) =>
        context.Database.ExecuteSqlRawAsync("DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = N'Ellam:CrawlOrganizationCheckpoint', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000; IF @result < 0 THROW 51071, 'Could not acquire crawl organization checkpoint lock', 1;", ct);

    private Task<int> AcquireOrganizationCheckpointLock(CancellationToken ct) => AcquireOrganizationCheckpointLock(db, ct);

    private Task<Organization?> FindSourceOrganization(Guid sourceId, string url, CancellationToken ct)
    {
        // The persisted SQL Server hash is HASHBYTES over NVARCHAR (UTF-16LE).
        // Seeking the existing (SourceId, SourceUrlHash) index avoids a broad
        // SERIALIZABLE range scan on the clustered primary key across sites.
        var urlHash = SHA256.HashData(Encoding.Unicode.GetBytes(url));
        return db.Organizations.SingleOrDefaultAsync(x => x.MergedIntoOrganizationId == null && x.SourceId == sourceId &&
            EF.Property<byte[]>(x, "SourceUrlHash") == urlHash && x.SourceUrl == url, ct);
    }
}
