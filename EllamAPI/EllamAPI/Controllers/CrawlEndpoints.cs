using System.Data;
using System.Text.RegularExpressions;
using Application;
using Domain;
using Infrastrcuture;
using EllamAPI.BackgroundJobs;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;
public static class CrawlEndpoints
{
    public static void MapCrawlEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPost("/reprocess-page", async (Guid sourceId, ReprocessPageRequest input, EllamDbContext db, IJobQueue queue, CancellationToken ct) => {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "ابتدا دسترسی منبع را بررسی کنید." });
            var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            if (access is not null && access.Mode != "Public") return Results.Conflict(new { error = "بازپردازش صفحه برای روش دسترسی انتخاب‌شده پشتیبانی نمی‌شود." });
            if (!CrawlHandler.TryCanonical(input.Url, source.BaseUrl, out var url)) return Results.BadRequest(new { error = "نشانی صفحه خارج از محدوده منبع است." });
            var hash = CrawlHandler.Hash(url);
            if (!await db.IndexedSourcePages.AnyAsync(x => x.SourceId == sourceId && x.UrlHash == hash && x.Url == url && x.HttpStatus == 200, ct)) return Results.Conflict(new { error = "فقط صفحه‌ای که قبلاً با موفقیت ایندکس شده قابل بازپردازش است." });
            var run = new CrawlRun { SourceId = sourceId, SourceRevision = source.Revision, AccessRevision = access?.Revision ?? 0, MaxPages = 1, MaxDepth = 0 };
            run.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, run.Id.ToString("N"), run.Id.ToString("D"), DateTimeOffset.UtcNow, ct);
            db.CrawlRuns.Add(run);
            db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = url, UrlHash = hash, Depth = 0 });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Accepted(value: run);
        });
        group.MapPost("/crawl", async (Guid sourceId, CrawlRequest input, EllamDbContext db, IJobQueue queue, IConfiguration configuration, CancellationToken ct) => {
            if (input.TemplateId != null || input.SegmentId != null || input.ResearchRequestId != null)
                return Results.BadRequest(new {error = "درخواست قدیمی پشتیبانی نمی‌شود. خزش را از صفحهٔ منابع تنظیم کنید."});
            if (!input.FullCrawl && (input.MaxPages is < 1 or > 200 || input.MaxDepth is < 0 or > 5)) return Results.BadRequest(new { error = "حداکثر صفحات باید بین ۱ تا ۲۰۰ و عمق بین صفر تا ۵ باشد." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "ابتدا دسترسی منبع را بررسی کنید." });
            var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            var browser = access?.Mode == "BrowserSession";
            if (access is not null && access.Mode is not ("Public" or "BearerToken" or "BrowserSession")) return Results.Conflict(new { error = "روش دسترسی برای خزش پشتیبانی نمی‌شود." });
            if (browser && (!configuration.GetValue<bool>("Crawl:EnableExperimentalDivarListing") || !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var sourceUri) || sourceUri.Scheme != Uri.UriSchemeHttps || sourceUri.IdnHost != "divar.ir")) return Results.Conflict(new { error = "خزش مرورگری برای این منبع فعال نیست." });
            if (browser && (input.FullCrawl || input.MaxPages < 2 || input.MaxDepth < 1 || !string.IsNullOrWhiteSpace(input.SitemapUrl))) return Results.BadRequest(new { error = "خزش دیوار محدود است؛ تعداد صفحه حداقل دو و عمق حداقل یک باشد؛ نقشه سایت پشتیبانی نمی‌شود." });
            if (access?.Mode == "BearerToken") {
                try { if ((await new SourceAccessStore(db).GetCredentialAsync(sourceId, ct))?.Token is null) return Results.Conflict(new { error = "توکن معتبر برای این منبع ذخیره نشده است." }); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException) { return Results.Conflict(new { error = "دسترسی امن منبع معتبر نیست؛ توکن را دوباره تنظیم کنید." }); }
                if (!string.IsNullOrWhiteSpace(input.SitemapUrl)) return Results.Conflict(new { error = "خزش نقشه سایت با توکن هنوز پشتیبانی نمی‌شود." });
            }
            if (!CrawlHandler.TryCanonical(source.BaseUrl, source.BaseUrl, out var root)) return Results.BadRequest(new { error = "نشانی منبع معتبر نیست." });
            if (browser) {
                if (!Uri.TryCreate(input.StartUrl, UriKind.Absolute, out var start) || start.Scheme != Uri.UriSchemeHttps || start.IdnHost != "divar.ir" || !start.IsDefaultPort || start.UserInfo.Length != 0 || start.Query.Length != 0 || start.Fragment.Length != 0 || !Regex.IsMatch(start.AbsolutePath, @"\A/s/[^/]+(?:/[^/]+)*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking) || !CrawlHandler.TryCanonical(input.StartUrl!, source.BaseUrl, out root)) return Results.BadRequest(new { error = "نشانی شروع باید نشانی مستقیم فهرست دیوار مانند https://divar.ir/s/tehran باشد." });
            }
            else if (!string.IsNullOrWhiteSpace(input.StartUrl) && !CrawlHandler.TryCanonical(input.StartUrl, source.BaseUrl, out root))
                return Results.BadRequest(new { error = "نشانی شروع باید HTTPS و در محدوده دامنه و مسیر منبع تأییدشده باشد." });
            if (!string.IsNullOrWhiteSpace(input.SitemapUrl) && (!input.FullCrawl || !CrawlHandler.TryCanonical(input.SitemapUrl, source.BaseUrl, out _))) return Results.BadRequest(new { error = "نقشه سایت باید در محدوده منبع و برای خزش کامل باشد." });
            var active = await db.CrawlRuns.Where(x => x.SourceId == sourceId && (x.Status == "Pending" || x.Status == "Running" || x.Status == "Paused")).ToListAsync(ct);
            foreach (var previous in active)
            {
                var status = await db.QueuedJobs.Where(x => x.Id == previous.JobId).Select(x => (QueuedJobStatus?)x.Status).SingleOrDefaultAsync(ct);
                if (status is QueuedJobStatus.Pending or QueuedJobStatus.Leased or QueuedJobStatus.Paused) return Results.Conflict(new { error = "یک خزش فعال یا متوقف‌شده برای این منبع وجود دارد." });
                previous.Status = "Stopped"; previous.CompletedAt ??= DateTimeOffset.UtcNow;
            }
            // Zero page limit denotes an unrestricted run; existing bounded runs retain their meaning.
            var run = new CrawlRun { SourceId = sourceId, SourceRevision = source.Revision, AccessRevision = access?.Revision ?? 0, MaxPages = input.FullCrawl ? 0 : input.MaxPages, MaxDepth = input.FullCrawl ? 0 : input.MaxDepth };
            run.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, run.Id.ToString("N"), run.Id.ToString("D"), DateTimeOffset.UtcNow, ct);
            db.CrawlRuns.Add(run);
            db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = root, UrlHash = CrawlHandler.Hash(root), Depth = 0 });
            var sitemap = input.SitemapUrl;
            var optional = false;
            if (access?.Mode != "BearerToken" && input.FullCrawl && string.IsNullOrWhiteSpace(sitemap) && new Uri(root).AbsolutePath == "/") { sitemap = new Uri(new Uri(root), "/sitemap.xml").AbsoluteUri; optional = true; }
            if (!string.IsNullOrWhiteSpace(sitemap) && CrawlHandler.TryCanonical(sitemap, source.BaseUrl, out var canonicalSitemap))
                db.CrawlSitemaps.Add(new CrawlSitemap { RunId = run.Id, Url = canonicalSitemap, UrlHash = CrawlHandler.Hash(canonicalSitemap), OptionalProbe = optional });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Accepted(value: run);
        });
        foreach (var action in new[] { "pause", "resume", "cancel" })
        {
            var requestedAction = action;
            group.MapPost($"/crawl-runs/{{runId:guid}}/{action}", (Guid sourceId, Guid runId, EllamDbContext db, CancellationToken ct) => Control(sourceId, runId, requestedAction, db, ct));
        }
        group.MapGet("/crawl-runs", async (Guid sourceId, int? page, int? pageSize, bool? activeFirst, EllamDbContext db, CancellationToken ct) => {
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 10, 1, 50);
            var query = db.CrawlRuns.AsNoTracking().Where(x => x.SourceId == sourceId);
            var total = await query.CountAsync(ct);
            var rows = await (from run in query join job in db.QueuedJobs.AsNoTracking() on run.JobId equals job.Id into jobs from job in jobs.DefaultIfEmpty() select new { run, queueStatus = job == null ? (QueuedJobStatus?)null : job.Status, queueError = job == null ? null : job.LastErrorCode, availableAt = job == null ? (DateTimeOffset?)null : job.AvailableAt, queueKind = job == null ? null : job.Kind })
                .OrderByDescending(x => activeFirst == true && (x.run.Status == "Pending" || x.run.Status == "Running") && (x.queueStatus == QueuedJobStatus.Pending || x.queueStatus == QueuedJobStatus.Leased))
                .ThenByDescending(x => activeFirst == true && x.run.Status == "Paused" && x.queueStatus == QueuedJobStatus.Paused)
                .ThenByDescending(x => x.run.CreatedAt).ThenByDescending(x => x.run.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            var runIds = rows.Select(x => x.run.Id).ToArray();
            var counts = await db.CrawlPages.AsNoTracking().Where(x => runIds.Contains(x.RunId)).GroupBy(x => x.RunId)
                .Select(g => new { RunId = g.Key, Discovered = g.Count(), Pending = g.Count(x => !x.Processed), Ambiguous = g.Count(x => x.CategoryAmbiguous) }).ToDictionaryAsync(x => x.RunId, ct);
            var pendingSitemaps = await db.CrawlSitemaps.AsNoTracking().Where(x => runIds.Contains(x.RunId) && !x.Completed).Select(x => x.RunId).Distinct().ToListAsync(ct);
            var source = await db.DiscoverySources.AsNoTracking().Where(x => x.Id == sourceId).Select(x => new { x.Status, x.Revision, x.BaseUrl }).SingleOrDefaultAsync(ct);
            var accessRevision = await db.SourceAccessSettings.AsNoTracking().Where(x => x.SourceId == sourceId).Select(x => (int?)x.Revision).SingleOrDefaultAsync(ct) ?? 0;
            var anotherActive = await (from other in db.CrawlRuns.AsNoTracking() join job in db.QueuedJobs.AsNoTracking() on other.JobId equals job.Id where other.SourceId == sourceId && (other.Status == "Pending" || other.Status == "Running" || other.Status == "Paused") && (job.Status == QueuedJobStatus.Pending || job.Status == QueuedJobStatus.Leased || job.Status == QueuedJobStatus.Paused) select other.Id).ToListAsync(ct);
            var now = DateTimeOffset.UtcNow;
            var host = Uri.TryCreate(source?.BaseUrl, UriKind.Absolute, out var address) ? address.IdnHost.TrimEnd('.').ToLowerInvariant() : "";
            var retryKey = DomainRequestThrottle.RetryKey(host);
            var throttle = await db.CrawlDomainThrottles.AsNoTracking().Where(t => (t.Host == host || t.Host == retryKey) && t.NextAllowedAt > now)
                .MaxAsync(t => (DateTimeOffset?)t.NextAllowedAt, ct);
            var items = rows.Select(x =>
            {
                var run = x.run;
                var count = counts.GetValueOrDefault(run.Id);
                var interrupted = (run.Status is "Pending" or "Running") && x.queueStatus is not (QueuedJobStatus.Pending or QueuedJobStatus.Leased)
                    || run.Status == "Paused" && x.queueStatus != QueuedJobStatus.Paused;
                var status = interrupted ? "Stopped" : run.Status;
                var reason = run.StopReason ?? (x.queueStatus is QueuedJobStatus.NeedsReview or QueuedJobStatus.DeadLetter ? x.queueError : null);
                string? blocked = status is not ("Stopped" or "Paused") ? null
                    : x.queueKind != CrawlHandler.Kind ? "وضعیت کار را در مرکز نظارت بررسی کنید."
                    : source is not { Status: SourceReviewStatus.Approved } || source.Revision != run.SourceRevision || accessRevision != run.AccessRevision ? "منبع یا دسترسی تغییر کرده است. پس از بررسی، اجرای تازه بسازید."
                    : (count?.Pending ?? 0) == 0 && !pendingSitemaps.Contains(run.Id) ? "صفحه یا نقشه‌ای برای ادامه باقی نمانده است."
                    : anotherActive.Any(id => id != run.Id) ? "ابتدا اجرای فعال دیگر این منبع را بررسی کنید."
                    : !CanResume(run.Status, run.StopReason, x.queueStatus, x.queueError) ? "ادامهٔ مستقیم ممکن نیست. علت توقف و وضعیت صف را بررسی کنید."
                    : null;
                return new
                {
                    run.Id, run.SourceId, Status = status, StopReason = SafeCrawlCode(reason),
                    CanResume = (status is "Stopped" or "Paused") && blocked is null, ResumeBlockReason = blocked,
                    NextAttemptAt = x.queueStatus == QueuedJobStatus.Pending && x.availableAt > now ? x.availableAt : null,
                    LastRetryReason = x.queueStatus == QueuedJobStatus.Pending ? SafeCrawlCode(x.queueError) : null,
                    HostAvailableAt = status is "Pending" or "Running" or "Paused" or "Stopped" ? throttle : null,
                    run.MaxPages, run.MaxDepth, FullCrawl = run.MaxPages == 0, DiscoveredPages = count?.Discovered ?? 0,
                    PendingPages = count?.Pending ?? 0, AmbiguousCategoryPages = count?.Ambiguous ?? 0,
                    run.ProcessedPages, run.FoundBusinesses, run.FailedPages, run.LastFetchedAt, run.CreatedAt, run.CompletedAt
                };
            });
            return Results.Ok(new { items, total, page = p, pageSize = size });
        });
    }

    private static string? SafeCrawlCode(string? code)
    {
        if (code is null) return null;
        return code is "HANDLER_EXCEPTION" or "LEASE_EXPIRED" or "USER_PAUSED" or "USER_CANCELLED" or "PROFILE_IN_USE"
            or "PROFILE_REVOKED" or "SESSION_PROFILE_NOT_FOUND" or "FETCH_UNAVAILABLE" or "PAGE_COVERAGE_INCOMPLETE"
            or "AUTH_FETCH_UNSUPPORTED" or "SOURCE_CHANGED" or "SOURCE_AUTH_EXPIRED" or "SITEMAP_DOCUMENT_LIMIT"
            or "SITEMAP_CHANGED_OR_INVALID" or "SITEMAP_FETCH_UNAVAILABLE" or "SITEMAP_INVALID" or "SITEMAP_INVALID_OR_UNAVAILABLE"
            or "SITEMAP_COVERAGE_INCOMPLETE" or "DIVAR_AD_FETCH_FAILED" or "DIVAR_CONTACT_BUDGET_EXHAUSTED"
            or "DIVAR_AD_CHECKPOINT_REJECTED" or "DIVAR_CONTACT_UNAVAILABLE" or "DIVAR_PAGE_WORKER_UNAVAILABLE"
            or "LISTING_COVERAGE_INCOMPLETE" or "LISTING_CHECKPOINT_REJECTED" or "LISTING_PROCESS_ERROR"
            || code.Length <= 64 && Regex.IsMatch(code, @"^(?:(?:SITEMAP_|SOURCE_)?HTTP_[1-5][0-9]{2}|SOURCE_ACCESS_(?:CHANGED|FETCH_FAILED|INVALID|NOT_READY|SITEMAP_UNSUPPORTED)|SOURCE_FETCH_(?:DNS|NETWORK|TIMEOUT|ENCODING|TOO_LARGE|NON_HTML|UNSAFE_ADDRESS|REDIRECT)|(?:CONTACT|BROWSER|LISTING|DIVAR)_(?:AUTH_REQUIRED|TIMEOUT|BROWSER_FAILED|ACCESS_CHALLENGE|ACCESS_DENIED|RATE_LIMITED|BUDGET_STORAGE_FAILED|BUDGET_CLOCK_ROLLBACK|SHARED_BUDGET_EXHAUSTED|REQUEST_BUDGET_EXHAUSTED))\z", RegexOptions.CultureInvariant)
            ? code : "CRAWL_ERROR";
    }

    public static async Task<IResult> Control(Guid sourceId, Guid runId, string action, EllamDbContext db, CancellationToken ct)
    {
        if (action is not ("pause" or "resume" or "cancel")) return Results.BadRequest();
        var jobId = await db.CrawlRuns.AsNoTracking().Where(x => x.Id == runId && x.SourceId == sourceId).Select(x => (Guid?)x.JobId).SingleOrDefaultAsync(ct);
        if (jobId is null) return Results.NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        // Serialize start and control operations for this source without taking
        // an exclusive source lock that would block the worker's source reads.
        var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
        // The worker obtains the job lock before modifying the run: use the same
        // order so an invalidated lease can never commit a stale observation.
        var job = await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={jobId.Value}").SingleOrDefaultAsync(ct);
        var run = await db.CrawlRuns.SingleOrDefaultAsync(x => x.Id == runId && x.SourceId == sourceId, ct);
        if (run is null || job is null || run.JobId != job.Id || job.Kind != CrawlHandler.Kind) return Results.NotFound();
        if (action == "pause" && run.Status == "Paused" && job.Status == QueuedJobStatus.Paused || action == "cancel" && run.Status == "Cancelled" && job.Status == QueuedJobStatus.Cancelled)
            return Results.Ok(new { run.Id, run.Status });
        if (action == "resume")
        {
            // Reservation remains in SQL: resuming does not reset or bypass the
            // per-contact interval or the daily budget.
            if (!CanResume(run.Status, run.StopReason, job.Status, job.LastErrorCode)) return Results.Conflict(new { error = "این خزش در وضعیت قابل ادامه نیست." });
            if (!await db.CrawlPages.AnyAsync(x => x.RunId == runId && !x.Processed, ct) && !await db.CrawlSitemaps.AnyAsync(x => x.RunId == runId && !x.Completed, ct)) return Results.Conflict(new { error = "صفحه یا نقشه سایتی برای ادامه این خزش باقی نمانده است." });
            if (source is null || source.Status != SourceReviewStatus.Approved || source.Revision != run.SourceRevision) return Results.Conflict(new { error = "وضعیت یا تنظیمات منبع تغییر کرده است؛ خزش جدید لازم است." });
            if ((await db.SourceAccessSettings.AsNoTracking().Where(x => x.SourceId == sourceId).Select(x => (int?)x.Revision).SingleOrDefaultAsync(ct) ?? 0) != run.AccessRevision) return Results.Conflict(new { error = "تنظیمات دسترسی تغییر کرده است؛ خزش جدید لازم است." });
            if (await (from other in db.CrawlRuns join otherJob in db.QueuedJobs on other.JobId equals otherJob.Id
                where other.SourceId == sourceId && other.Id != run.Id && (other.Status == "Pending" || other.Status == "Running" || other.Status == "Paused") && (otherJob.Status == QueuedJobStatus.Pending || otherJob.Status == QueuedJobStatus.Leased || otherJob.Status == QueuedJobStatus.Paused)
                select other.Id).AnyAsync(ct)) return Results.Conflict(new { error = "خزش دیگری برای منبع وجود دارد." });
            job.Status = QueuedJobStatus.Pending; job.Attempts = 0; job.AvailableAt = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct); job.LastErrorCode = null; job.CompletedAt = null;
            job.LeaseToken = null; job.LeaseExpiresAt = null; job.LeaseSafeToRetry = false;
            run.Status = "Pending"; run.StopReason = null; run.CompletedAt = null;
        }
        else
        {
            if (run.Status is not ("Pending" or "Running" or "Paused") || job.Status is not (QueuedJobStatus.Pending or QueuedJobStatus.Leased or QueuedJobStatus.Paused)) return Results.Conflict(new { error = "وضعیت فعلی خزش اجازه این عملیات را نمی‌دهد." });
            if (action == "pause" && run.Status == "Paused") return Results.Conflict(new { error = "وضعیت صف خزش معتبر نیست." });
            job.Status = action == "pause" ? QueuedJobStatus.Paused : QueuedJobStatus.Cancelled;
            job.LeaseToken = null; job.LeaseExpiresAt = null; job.LeaseSafeToRetry = false;
            run.Status = action == "pause" ? "Paused" : "Cancelled";
            run.StopReason = action == "pause" ? "USER_PAUSED" : "USER_CANCELLED";
            if (action == "cancel") { run.CompletedAt = DateTimeOffset.UtcNow; job.CompletedAt = run.CompletedAt; }
        }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Results.Ok(new { run.Id, run.Status });
    }

    private static bool CanResume(string status, string? stopReason, QueuedJobStatus? queueStatus, string? queueError)
    {
        if (status == "Paused" && queueStatus == QueuedJobStatus.Paused) return true;
        // A crawler checkpoint commits under the lease fence; an interrupted
        // handler can therefore safely retry its still-pending frontier. Do not
        // turn arbitrary dead letters or source access refusals into retries.
        if (status is "Pending" or "Running" && stopReason is null && queueStatus == QueuedJobStatus.NeedsReview && queueError is "HANDLER_EXCEPTION" or "LEASE_EXPIRED") return true;
        return status == "Stopped" && queueStatus == QueuedJobStatus.Completed && stopReason is "SOURCE_ACCESS_FETCH_FAILED" or "SOURCE_FETCH_NETWORK" or "SOURCE_FETCH_DNS" or "SOURCE_FETCH_TIMEOUT" or "DIVAR_CONTACT_BUDGET_EXHAUSTED" or "DIVAR_AD_FETCH_FAILED" or "LISTING_TIMEOUT" or "LISTING_BROWSER_FAILED" or "LISTING_AUTH_REQUIRED" or "LISTING_ACCESS_CHALLENGE" or "LISTING_ACCESS_DENIED" or "LISTING_RATE_LIMITED" or "LISTING_SHARED_BUDGET_EXHAUSTED" or "LISTING_REQUEST_BUDGET_EXHAUSTED" or "BROWSER_RATE_LIMITED" or "BROWSER_AUTH_REQUIRED" or "BROWSER_ACCESS_DENIED" or "BROWSER_ACCESS_CHALLENGE" or "BROWSER_REQUEST_BUDGET_EXHAUSTED" or "BROWSER_SHARED_BUDGET_EXHAUSTED" or "PROFILE_IN_USE" or "SESSION_PROFILE_NOT_FOUND" or "CONTACT_ACCESS_DENIED" or "CONTACT_RATE_LIMITED";
    }
}
public sealed record CrawlRequest(int MaxPages, int MaxDepth, bool FullCrawl = false, string? SitemapUrl = null, string? StartUrl = null, Guid? SegmentId = null, Guid? TemplateId = null, Guid? ResearchRequestId = null);
public sealed record ReprocessPageRequest(string Url);
