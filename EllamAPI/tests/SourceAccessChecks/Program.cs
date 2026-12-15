using System.Text;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

var name = "EllamSourceAccessTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    using (var safeFailure = JsonDocument.Parse("{\"status\":\"failed\",\"error_code\":\"BROWSER_RATE_LIMITED\"}"))
        if (BrowserSessions.SafeFailureCode(safeFailure.RootElement) != "BROWSER_RATE_LIMITED") throw new Exception("Safe browser failure lost.");
    using (var unsafeFailure = JsonDocument.Parse("{\"status\":\"failed\",\"error_code\":\"private-text\"}"))
        if (BrowserSessions.SafeFailureCode(unsafeFailure.RootElement) is not null) throw new Exception("Untrusted browser failure accepted.");
    using (var validAdvertiser = JsonDocument.Parse("{\"advertiser\":{\"kind\":\"business\",\"reason\":\"explicit_advertiser_type\",\"evidence\":[\"explicit_business_type\"]}}"))
        if (!BrowserSessions.TryReadAdvertiser(validAdvertiser.RootElement, out var a) || a?.Kind != "business") throw new Exception("Valid advertiser rejected.");
    using (var invalidAdvertiser = JsonDocument.Parse("{\"advertiser\":{\"kind\":\"business\",\"reason\":\"no_explicit_evidence\",\"evidence\":[]}}"))
        if (BrowserSessions.TryReadAdvertiser(invalidAdvertiser.RootElement, out _)) throw new Exception("Inconsistent advertiser accepted.");
    using (var profile = JsonDocument.Parse("""{"professional_profile":{"kind":"business","reason":"attached_professional_profile","profile_url":"https://divar.ir/pro/Test123","business_name":"Test shop"},"location":{"location_text":"Area","address":"Street","latitude":35.7,"longitude":51.4}}"""))
        if (!BrowserSessions.TryReadProfileAndLocation(profile.RootElement, out var p, out var l) || p?.ProfileUrl != "https://divar.ir/pro/Test123" || l?.Latitude != 35.7 || l.Longitude != 51.4) throw new Exception("Valid profile and coordinates rejected.");
    using (var invalidProfile = JsonDocument.Parse("""{"professional_profile":{"kind":"business","reason":"attached_professional_profile","profile_url":"https://evil.test/pro/Test123","business_name":"Test shop"}}"""))
        if (BrowserSessions.TryReadProfileAndLocation(invalidProfile.RootElement, out _, out _)) throw new Exception("Foreign profile accepted.");
    using (var invalidLocation = JsonDocument.Parse("""{"location":{"latitude":91,"longitude":51}}"""))
        if (BrowserSessions.TryReadProfileAndLocation(invalidLocation.RootElement, out _, out _)) throw new Exception("Invalid coordinate accepted.");
    await db.Database.MigrateAsync();
    if (db.Database.HasPendingModelChanges()) throw new Exception("Model snapshot is inconsistent.");
    if (CrawlHandler.RequestIntervalSeconds(null, "divar.ir") < 15) throw new Exception("Divar page interval floor missing.");
    var rateConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Crawl:DivarContactDailyLimit"] = "1" }).Build();
    if (!(await DivarContactThrottle.TryAcquireAsync(db, rateConfig, default)).Allowed) throw new Exception("First contact reservation failed.");
    if ((await DivarContactThrottle.TryAcquireAsync(db, rateConfig, default)).Allowed) throw new Exception("Contact interval not enforced.");
    await db.CrawlDomainThrottles.Where(x => x.Host == DivarContactThrottle.Key).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAllowedAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    if ((await DivarContactThrottle.TryAcquireAsync(db, rateConfig, default)).Allowed) throw new Exception("Contact daily limit not enforced.");
    await DivarContactThrottle.DeferAsync(db, default);
    var deferred = await db.CrawlDomainThrottles.AsNoTracking().SingleAsync(x => x.Host == DivarContactThrottle.Key);
    if (deferred.NextAllowedAt < DateTimeOffset.UtcNow.AddMinutes(50)) throw new Exception("Contact backoff not persisted.");
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://example.test/" };
    db.DiscoverySources.Add(source); await db.SaveChangesAsync();
    var store = new SourceAccessStore(db);
    var token = "secret-test-token-123456";
    var saved = await store.SaveAsync(source.Id, new("BearerToken", token), default);
    if (saved is not { HasToken: true, Operational: true }) throw new Exception("Invalid bearer status.");
    var row = await db.SourceAccessSettings.SingleAsync();
    if (Encoding.UTF8.GetString(row.TokenCiphertext!).Contains(token)) throw new Exception("Plaintext token stored.");
    var credential = await store.GetCredentialAsync(source.Id, default);
    if (credential?.Token != token) throw new Exception("Credential did not round-trip.");
    var retained = await store.SaveAsync(source.Id, new("BearerToken", null), default);
    if (retained is not { HasToken: true } || (await store.GetCredentialAsync(source.Id, default))?.Token != token) throw new Exception("Token unexpectedly replaced.");
    source.BaseUrl = "https://changed.test/"; await db.SaveChangesAsync();
    if ((await store.GetViewAsync(source.Id, default))?.HasToken != false) throw new Exception("Old credential considered valid for new host.");
    try { await store.GetCredentialAsync(source.Id, default); throw new Exception("Changed host accepted old credential."); } catch (InvalidOperationException) { }
    var cleared = await store.SaveAsync(source.Id, new("BearerToken", null, true), default);
    if (cleared is not { HasToken: false, Operational: false }) throw new Exception("Token was not cleared.");
    var publicView = await store.SaveAsync(source.Id, new("Public", null), default);
    if (publicView is not { Operational: true }) throw new Exception("Public mode not available.");
    var browser = await store.SaveAsync(source.Id, new("BrowserSession", null), default);
    if (browser is not { Operational: false }) throw new Exception("Browser incorrectly marked operational.");
    try { await store.GetCredentialAsync(source.Id, default); throw new Exception("Browser access incorrectly accepted."); } catch (InvalidOperationException) { }
    var secureSource = new DiscoverySource { Name = "Private fixture", BaseUrl = "https://private.example/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(secureSource); await db.SaveChangesAsync();
    await store.SaveAsync(secureSource.Id, new("BearerToken", token), default);
    var queue = new SqlJobQueue(db);
    async Task<(CrawlRun run, JobLease lease)> StartPrivateRun()
    {
        db.ChangeTracker.Clear();
        var revision = await db.SourceAccessSettings.Where(x => x.SourceId == secureSource.Id).Select(x => x.Revision).SingleAsync();
        var run = new CrawlRun { SourceId = secureSource.Id, SourceRevision = secureSource.Revision, AccessRevision = revision, MaxPages = 1 };
        run.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, run.Id.ToString("N"), run.Id.ToString(), DateTimeOffset.UtcNow);
        db.CrawlRuns.Add(run); db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = secureSource.BaseUrl, UrlHash = CrawlHandler.Hash(secureSource.BaseUrl) });
        await db.SaveChangesAsync();
        return (run, await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Missing crawl lease."));
    }
    var (successfulRun, successfulLease) = await StartPrivateRun();
    var successfulPreview = new SecurePreview();
    await new CrawlHandler(db, successfulPreview).HandleAsync(successfulLease, default);
    db.ChangeTracker.Clear();
    if (!successfulPreview.Called || !await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == successfulRun.Id) || !await db.CrawlPages.AnyAsync(x => x.RunId == successfulRun.Id && x.Processed)) throw new Exception("Authorized page was not committed.");
    await queue.CompleteAsync(successfulLease);
    var (unauthorizedRun, unauthorizedLease) = await StartPrivateRun();
    var unauthorizedPreview = new SecurePreview(unauthorized: true);
    await new CrawlHandler(db, unauthorizedPreview).HandleAsync(unauthorizedLease, default);
    db.ChangeTracker.Clear();
    var unauthorizedResult = await db.CrawlRuns.SingleAsync(x => x.Id == unauthorizedRun.Id);
    if (!unauthorizedPreview.Called || unauthorizedResult.StopReason != "SOURCE_AUTH_EXPIRED" || unauthorizedResult.ProcessedPages != 0 || !await db.CrawlPages.AnyAsync(x => x.RunId == unauthorizedRun.Id && !x.Processed)) throw new Exception("401 did not retain the frontier.");
    await queue.CompleteAsync(unauthorizedLease);
    foreach (var (failure, expectedReason, retry) in new[] {
        (new DiscoveryPreviewException("sensitive response text", failureCode: "SOURCE_FETCH_NON_HTML"), "SOURCE_FETCH_NON_HTML", false),
        (new DiscoveryPreviewException("sensitive response text", failureCode: "SOURCE_ACCESS_FETCH_FAILED"), "SOURCE_ACCESS_FETCH_FAILED", false),
        (new DiscoveryPreviewException("sensitive response text", 404), "HTTP_404", false),
        (new DiscoveryPreviewException("sensitive response text", 403), "HTTP_403", false),
        (new DiscoveryPreviewException("sensitive response text", 429), "HTTP_429", false),
        (new DiscoveryPreviewException("sensitive response text", 503), "HTTP_503", true),
        (new DiscoveryPreviewException("sensitive response text", failureCode: "SOURCE_FETCH_TIMEOUT"), "SOURCE_FETCH_TIMEOUT", true)
    })
    {
        var (failedRun, failedLease) = await StartPrivateRun();
        var failureResult = await new CrawlHandler(db, new FailingPreview(failure)).HandleAsync(failedLease, default);
        db.ChangeTracker.Clear();
        var observed = await db.CrawlRuns.SingleAsync(x => x.Id == failedRun.Id);
        if (observed.ProcessedPages != 0 || !await db.CrawlPages.AnyAsync(x => x.RunId == failedRun.Id && !x.Processed)) throw new Exception("Failed fetch consumed frontier.");
        if (retry ? failureResult.Failure != JobFailure.Retryable || failureResult.ErrorCode != expectedReason : observed.StopReason != expectedReason) throw new Exception("Failure classification incorrect: " + expectedReason);
        await queue.CompleteAsync(failedLease);
        if (expectedReason is "SOURCE_ACCESS_FETCH_FAILED" or "HTTP_403" or "HTTP_429")
        {
            db.ChangeTracker.Clear();
            var resumeResult = await CrawlEndpoints.Control(secureSource.Id, failedRun.Id, "resume", db, default);
            if (resumeResult is not IStatusCodeHttpResult status || status.StatusCode != (expectedReason == "SOURCE_ACCESS_FETCH_FAILED" ? 200 : 409)) throw new Exception("Unsafe resume eligibility: " + expectedReason);
            if (expectedReason == "SOURCE_ACCESS_FETCH_FAILED")
            {
                db.ChangeTracker.Clear();
                if (!await db.CrawlPages.AnyAsync(x => x.RunId == failedRun.Id && !x.Processed) || await db.CrawlPages.CountAsync(x => x.RunId == failedRun.Id) != 1) throw new Exception("Resume did not preserve frontier.");
                await CrawlEndpoints.Control(secureSource.Id, failedRun.Id, "cancel", db, default);
            }
        }
    }
    var (changedRun, changedLease) = await StartPrivateRun();
    var changedPreview = new SecurePreview(beforeReturn: async () => {
        await using var other = new EllamDbContext(options);
        await new SourceAccessStore(other).SaveAsync(secureSource.Id, new("BearerToken", "new-secret-token-123456"), default);
    });
    await new CrawlHandler(db, changedPreview).HandleAsync(changedLease, default);
    db.ChangeTracker.Clear();
    var changedResult = await db.CrawlRuns.SingleAsync(x => x.Id == changedRun.Id);
    if (!changedPreview.Called || changedResult.StopReason != "SOURCE_ACCESS_CHANGED" || changedResult.ProcessedPages != 0 || await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == changedRun.Id)) throw new Exception("Changed credential accepted stale data.");
    await queue.CompleteAsync(changedLease);
    var (lostRun, lostLease) = await StartPrivateRun();
    var lostPreview = new SecurePreview(beforeReturn: async () => {
        await using var other = new EllamDbContext(options);
        var job = await other.QueuedJobs.SingleAsync(x => x.Id == lostLease.Id);
        job.Status = QueuedJobStatus.Paused; job.LeaseToken = null; job.LeaseExpiresAt = null;
        await other.SaveChangesAsync();
    });
    await new CrawlHandler(db, lostPreview).HandleAsync(lostLease, default);
    db.ChangeTracker.Clear();
    if (!lostPreview.Called || await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == lostRun.Id) || !await db.CrawlPages.AnyAsync(x => x.RunId == lostRun.Id && !x.Processed)) throw new Exception("Lost lease accepted stale data.");
    db.DiscoverySources.Remove(source); await db.SaveChangesAsync();
    if (await db.SourceAccessSettings.AnyAsync(x => x.SourceId == source.Id)) throw new Exception("Access settings not removed with source.");
    Console.WriteLine("Source access SQL and encryption checks passed.");
}
finally { await db.Database.EnsureDeletedAsync(); }

sealed class SecurePreview(bool unauthorized = false, Func<Task>? beforeReturn = null) : IDiscoveryPreview
{
    public bool Called { get; private set; }
    public Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct) => throw new Exception("Anonymous fetch was called.");
    public async Task<PreviewObservation> FetchForAuthenticatedCrawl(string url, string allowedHost, bool allLinks, string bearerToken, string? rulesJson, CancellationToken ct)
    {
        Called = true;
        if (string.IsNullOrEmpty(bearerToken) || allowedHost != "private.example") throw new Exception("Credential or host missing.");
        if (beforeReturn is not null) await beforeReturn();
        if (unauthorized) throw new DiscoveryPreviewException("HTTP 401", 401);
        return new PreviewObservation(url, "Fixture", [], null, "unknown", "requires_policy_check", BusinessName: "Private business", IsBusinessDetail: true);
    }
}

sealed class FailingPreview(DiscoveryPreviewException failure) : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct) => throw new Exception("Anonymous fetch was called.");
    public Task<PreviewObservation> FetchForAuthenticatedCrawl(string url, string allowedHost, bool allLinks, string bearerToken, string? rulesJson, CancellationToken ct) => throw failure;
}
