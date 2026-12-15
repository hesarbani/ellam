using EllamAPI.BackgroundJobs;
using EllamAPI;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Infrastrcuture;
using Application;
using Domain;
using System.Text.Json;

await DivarContinuousSessionChecks.RunAsync();
await using (var migrationDb = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer("Server=localhost;Database=EllamOfflineMigrationCheck;Trusted_Connection=True;TrustServerCertificate=True").Options))
{
    var migrationSql = migrationDb.GetService<IMigrator>().GenerateScript("20261204000300_AddCrawlSchedule", "20261205000100_AddDivarContinuousTargets");
    if (!migrationSql.Contains("TargetUrlsJson") || !migrationSql.Contains("TargetCursor") || !migrationSql.Contains("ListingUrl") || !migrationSql.Contains("ContinuousEnabled"))
        throw new Exception("Continuous target migration incomplete");
}
var legacyRequest = JsonSerializer.Deserialize<CrawlScheduleRequest>("""{"enabled":false,"listingUrl":"https://divar.ir/s/iran","intervalSeconds":60,"processingPerMinute":1,"revision":1}""", new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (legacyRequest is null || legacyRequest.ContinuousEnabled is not null) throw new Exception("Legacy settings request cannot preserve the existing mode");
if (!CrawlScheduleEndpoints.TryNormalizeTargets(["https://divar.ir/s/iran", "https://divar.ir/s/tehran/real-estate"], out var targets) || targets.Length != 2)
    throw new Exception("Valid multiple targets rejected");
foreach (var bad in new[] { Array.Empty<string>(), ["https://evil.test/s/tehran"], ["https://divar.ir/s/iran", "https://divar.ir/s/iran"], ["https://divar.ir/s/iran?x=1"] })
    if (CrawlScheduleEndpoints.TryNormalizeTargets(bad, out _)) throw new Exception("Invalid target list accepted");
if (CrawlScheduleEndpoints.ReadTargets(new CrawlSchedule { ListingUrl = "https://divar.ir/s/iran" })?.Length != 1 ||
    CrawlScheduleEndpoints.ReadTargets(new CrawlSchedule { ListingUrl = "https://divar.ir/s/iran", TargetUrlsJson = "{" }) is not null)
    throw new Exception("Stored target validation failed");
var listingChange = new CrawlAdvertisementIndex { Status = "Pending", SourceRevision = 1, AccessRevision = 2, ListingUrl = "https://divar.ir/s/iran" };
if (DivarScheduledDiscovery.RefreshPendingListing(listingChange, "https://divar.ir/s/tehran", 2, 2) ||
    DivarScheduledDiscovery.RefreshPendingListing(listingChange, "https://divar.ir/s/tehran", 1, 3) ||
    listingChange.ListingUrl != "https://divar.ir/s/iran") throw new Exception("Changed source/access revision accepted");
foreach (var terminalStatus in new[] { "Completed", "Skipped", "NeedsReview" })
{
    listingChange.Status = terminalStatus;
    if (DivarScheduledDiscovery.RefreshPendingListing(listingChange, "https://divar.ir/s/tehran", 1, 2)) throw new Exception("Terminal ad was revived");
}
listingChange.Status = "Pending";
if (!DivarScheduledDiscovery.RefreshPendingListing(listingChange, "https://divar.ir/s/tehran", 1, 2) || listingChange.ListingUrl != "https://divar.ir/s/tehran") throw new Exception("Pending listing was not refreshed");
foreach (var code in new[] { "LISTING_NO_VISIBLE_LINKS", "LISTING_NAVIGATION_FAILED", "CONTINUOUS_NAVIGATION_FAILED", "CONTINUOUS_PROCESS_FAILED" })
{
    var failedOutput = JsonSerializer.Serialize(new { status = "failed", error_code = code });
    if (DivarListingOutput.TryParse(failedOutput, out _, out var parsedError) || parsedError != code) throw new Exception("Listing failure was not preserved: " + code);
}

using (var validPreview = JsonDocument.Parse("""{"status":"completed","auth_status":"unknown","http_status":200,"observation":{"source_url":"https://divar.ir/v/a/id","title":"Ad","phones":[]},"contact_state":"unavailable","advertiser":{"kind":"unknown","reason":"no_explicit_evidence","evidence":[]}}"""))
{
    if (BrowserSessions.ParsePreview(validPreview.RootElement, "https://divar.ir/v/a/id", false) is null) throw new Exception("Valid browser observation rejected");
    if (BrowserSessions.ParsePreview(validPreview.RootElement, "https://divar.ir/v/other/id2", false) is not null) throw new Exception("Observation URL mismatch accepted");
}
using (var malformedPreview = JsonDocument.Parse("""{"status":"completed","auth_status":"unknown","http_status":200,"observation":{}}"""))
    if (BrowserSessions.ParsePreview(malformedPreview.RootElement, "https://divar.ir/v/a/id", false) is not null) throw new Exception("Malformed observation accepted");

var environment = new TestEnvironment { ContentRootPath = Path.GetFullPath("EllamAPI") };
try
{
    await using var missing = await DivarContinuousConnection.StartAsync(new ConfigurationBuilder().Build(), environment, Guid.NewGuid(), CancellationToken.None);
    throw new Exception("A missing browser profile was accepted");
}
catch (BrowserPreviewFailure failure) when (failure.Code == "SESSION_PROFILE_NOT_FOUND") { }
var transport = new FakeContinuousTransport();
await using (var continuous = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(transport)))
{
    var sourceId = Guid.NewGuid();
    var (first, error) = await continuous.ObserveListing(sourceId, "https://divar.ir/s/tehran", default);
    if (first is null || error is not null) throw new Exception("Continuous listing failed");
    var ad = await continuous.ObserveAdvertisement(sourceId, "https://divar.ir/s/tehran", "https://divar.ir/v/a/id", default);
    if (ad is null) throw new Exception("Continuous ad failed");
    await continuous.ObserveListing(sourceId, "https://divar.ir/s/tehran", default);
    if (!transport.Operations.SequenceEqual(new[] { "listing", "preflight", "ad", "return" })) throw new Exception("Continuous navigation did not return to listing");
    transport.MissingAd = true;
    var reservations = 0;
    try { await continuous.ObserveAdvertisement(sourceId, "https://divar.ir/s/tehran", "https://divar.ir/v/a/id", default, _ => { reservations++; return Task.FromResult<TimeSpan?>(null); }); throw new Exception("Missing ad accepted"); }
    catch (BrowserPreviewFailure failure) when (failure.Code == "CONTINUOUS_AD_NOT_VISIBLE") { }
    if (reservations != 0) throw new Exception("An absent ad consumed contact quota");
    transport.MissingAd = false;
    await continuous.ObserveListing(sourceId, "https://divar.ir/s/tehran", default);
    if (transport.Operations[^1] != "listing") throw new Exception("Missing ad left stale navigation state");
    var callsBeforeDeferred = transport.Operations.Count;
    try { await continuous.ObserveAdvertisement(sourceId, "https://divar.ir/s/tehran", "https://divar.ir/v/a/id", default, _ => Task.FromResult<TimeSpan?>(TimeSpan.FromSeconds(30))); throw new Exception("Exhausted quota accepted"); }
    catch (DivarContactDeferred deferred) when (deferred.RetryAfter == TimeSpan.FromSeconds(30)) { }
    if (transport.Operations.Count != callsBeforeDeferred + 1 || transport.Operations[^1] != "preflight") throw new Exception("An exhausted quota opened the ad");
    var beforeRevocation = transport.Operations.Count;
    try { await continuous.ObserveAdvertisement(sourceId, "https://divar.ir/s/tehran", "https://divar.ir/v/a/id", default, _ => throw new DivarObservationRevoked()); throw new Exception("Revoked observation accepted"); }
    catch (DivarObservationRevoked) { }
    if (transport.Operations.Count != beforeRevocation + 1 || transport.Operations[^1] != "preflight") throw new Exception("Revoked observation opened the ad");
    transport.Challenge = true;
    var (_, challenge) = await continuous.ObserveListing(sourceId, "https://divar.ir/s/tehran", default);
    if (challenge != "LISTING_ACCESS_CHALLENGE" || !transport.Disposed) throw new Exception("Continuous challenge was not stopped");
}
var malformedTransport = new FakeContinuousTransport { MalformedAd = true };
await using (var malformedSession = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(malformedTransport)))
{
    var rejected = await malformedSession.ObserveAdvertisement(Guid.NewGuid(), "https://divar.ir/s/tehran", "https://divar.ir/v/a/id", default);
    if (rejected is not null || !malformedTransport.Disposed) throw new Exception("Malformed ad did not release its browser");
}
var result = await new DivarListingRunner(new ConfigurationBuilder().Build(), environment)
    .Observe(Guid.NewGuid(), "http://outside.invalid/s/tehran/a", CancellationToken.None);
if (result.Observation is not null || result.Error != "URL_NOT_ALLOWED") throw new Exception("Runner did not propagate the safe agent failure.");
Console.WriteLine("Divar listing runner offline failure check passed");
foreach (var code in new[] { "PROFILE_IN_USE", "SESSION_PROFILE_NOT_FOUND", "BROWSER_FETCH_FAILED" })
{
    using var failure = JsonDocument.Parse(JsonSerializer.Serialize(new { status = "failed", error_code = code }));
    if (BrowserSessions.SafeFailureCode(failure.RootElement) != code) throw new Exception("Safe browser failure was discarded: " + code);
}
using (var failure = JsonDocument.Parse("{\"status\":\"failed\",\"error_code\":\"UNRECOGNIZED_ERROR\"}"))
    if (BrowserSessions.SafeFailureCode(failure.RootElement) is not null) throw new Exception("Unsafe browser failure accepted");
using (var nonFailure = JsonDocument.Parse("{\"status\":\"completed\",\"error_code\":\"PROFILE_IN_USE\"}"))
    if (BrowserSessions.SafeFailureCode(nonFailure.RootElement) is not null) throw new Exception("Non-failure accepted");
if (Environment.GetEnvironmentVariable("ELLAM_DIVAR_SQL_TEST") == "1")
{
    var database = "EllamDivarCheckpoint_" + Guid.NewGuid().ToString("N");
    var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
    await using var db = new EllamDbContext(options);
    try
    {
        await db.GetService<IMigrator>().MigrateAsync("20261204000300_AddCrawlSchedule");
        var source = new DiscoverySource { Name = "migration fixture", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved, Revision = 1 };
        db.DiscoverySources.Add(source);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [CrawlSchedules] ([SourceId],[Enabled],[ListingUrl],[IntervalSeconds],[ProcessingPerMinute],[Revision]) VALUES ({source.Id},{true},{"https://divar.ir/s/iran"},60,1,7)");
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var preserved = await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        if (!preserved.Enabled || preserved.ListingUrl != "https://divar.ir/s/iran" || preserved.Revision != 7 || preserved.ContinuousEnabled || preserved.TargetCursor != 0 || preserved.TargetUrlsJson != null)
            throw new Exception("Continuous migration did not preserve the previous schedule and safe defaults");
        Console.WriteLine("Divar migration preserved existing schedule and safe defaults");
    }
    finally { await db.Database.EnsureDeletedAsync(); db.ChangeTracker.Clear(); }
    try
    {
        await db.Database.EnsureCreatedAsync();
        var source = new DiscoverySource { Name = "test", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved, Revision = 1 };
        var job = new QueuedJob { Kind = CrawlHandler.Kind, IdempotencyKey = "test", Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        var run = new CrawlRun { SourceId = source.Id, SourceRevision = 1, AccessRevision = 1, JobId = job.Id, MaxPages = 10, MaxDepth = 3 };
        var page = new CrawlPage { RunId = run.Id, Url = "https://divar.ir/s/tehran/a", UrlHash = CrawlHandler.Hash("https://divar.ir/s/tehran/a") };
        db.DiscoverySources.Add(source); db.QueuedJobs.Add(job); db.CrawlRuns.Add(run); db.CrawlPages.Add(page);
        db.SourceAccessSettings.Add(new SourceAccessSetting { SourceId = source.Id, Revision = 1, Mode = "BrowserSession" });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var checkpoint = new DivarListingCheckpoint(db);
        var lease = new JobLease(job.Id, job.LeaseToken!.Value, job.Kind, job.IdempotencyKey, "", 1, job.LeaseExpiresAt!.Value);
        var observation = new DivarListingObservation(["https://divar.ir/v/a/id"], ["https://divar.ir/s/tehran/b"], false);
        if (await checkpoint.CommitAsync(lease with { Token = Guid.NewGuid() }, run.Id, page.Id, observation, default)) throw new Exception("Stale lease committed");
        if (await checkpoint.CommitAsync(lease, run.Id, page.Id, new(["https://evil.test/v/a/id"], [], false), default)) throw new Exception("Foreign link committed");
        if (!await checkpoint.CommitAsync(lease, run.Id, page.Id, observation, default)) throw new Exception("Valid checkpoint refused");
        db.ChangeTracker.Clear();
        if (await db.CrawlPages.CountAsync(x => x.RunId == run.Id) != 3 || !(await db.CrawlPages.SingleAsync(x => x.Id == page.Id)).Processed ||
            (await db.CrawlRuns.SingleAsync(x => x.Id == run.Id)).StopReason != "LISTING_COVERAGE_INCOMPLETE") throw new Exception("Checkpoint result invalid");
        if (await checkpoint.CommitAsync(lease, run.Id, page.Id, observation, default)) throw new Exception("Page committed twice");
        db.ChangeTracker.Clear();
        var boundedJob = new QueuedJob { Kind = CrawlHandler.Kind, IdempotencyKey = "bounded", Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        var boundedRun = new CrawlRun { SourceId = source.Id, SourceRevision = 1, AccessRevision = 1, JobId = boundedJob.Id, MaxPages = 2, MaxDepth = 1 };
        var boundedPage = new CrawlPage { RunId = boundedRun.Id, Url = "https://divar.ir/s/tehran/a", UrlHash = CrawlHandler.Hash("https://divar.ir/s/tehran/a") };
        db.QueuedJobs.Add(boundedJob); db.CrawlRuns.Add(boundedRun); db.CrawlPages.Add(boundedPage); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var boundedLease = new JobLease(boundedJob.Id, boundedJob.LeaseToken!.Value, boundedJob.Kind, boundedJob.IdempotencyKey, boundedRun.Id.ToString(), 1, boundedJob.LeaseExpiresAt!.Value);
        if (!await checkpoint.CommitAsync(boundedLease, boundedRun.Id, boundedPage.Id, observation, default)) throw new Exception("Bounded checkpoint refused");
        db.ChangeTracker.Clear();
        var children = await db.CrawlPages.AsNoTracking().Where(x => x.RunId == boundedRun.Id && x.Id != boundedPage.Id).Select(x => x.Url).ToListAsync();
        if (children.Count != 1 || children[0] != "https://divar.ir/v/a/id") throw new Exception("Depth-limited listing consumed ad budget");
        var job2 = new QueuedJob { Kind = CrawlHandler.Kind, IdempotencyKey = "handler-test", Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        var run2 = new CrawlRun { SourceId = source.Id, SourceRevision = 1, AccessRevision = 1, JobId = job2.Id, MaxPages = 10, MaxDepth = 3 };
        var page2 = new CrawlPage { RunId = run2.Id, Url = "https://divar.ir/s/tehran/a", UrlHash = CrawlHandler.Hash("https://divar.ir/s/tehran/a") };
        db.QueuedJobs.Add(job2); db.CrawlRuns.Add(run2); db.CrawlPages.Add(page2); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var lease2 = new JobLease(job2.Id, job2.LeaseToken!.Value, job2.Kind, job2.IdempotencyKey, run2.Id.ToString(), 1, job2.LeaseExpiresAt!.Value);
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Crawl:EnableExperimentalDivarListing"] = "true" }).Build();
        var fakeRunner = new FakeListingRunner(new([], ["https://divar.ir/s/tehran/b"], false), null);
        var handler = new CrawlHandler(db, new FakePreview(), settings, fakeRunner);
        if (!(await handler.HandleAsync(lease2, default)).Yielded || fakeRunner.Calls != 1) throw new Exception("Handler did not checkpoint bounded listing");
        db.ChangeTracker.Clear();
        if (!(await db.CrawlPages.SingleAsync(x => x.Id == page2.Id)).Processed || await db.CrawlPages.CountAsync(x => x.RunId == run2.Id) != 2) throw new Exception("Handler frontier missing");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        var next = await db.CrawlPages.AsNoTracking().Where(x => x.RunId == run2.Id && !x.Processed && x.Url.Contains("/s/")).FirstAsync();
        fakeRunner.Error = "LISTING_RATE_LIMITED"; fakeRunner.Observation = null;
        if ((await handler.HandleAsync(lease2, default)).Yielded) throw new Exception("Limited handler continued");
        db.ChangeTracker.Clear();
        if ((await db.CrawlRuns.SingleAsync(x => x.Id == run2.Id)).StopReason != "LISTING_RATE_LIMITED" || (await db.CrawlPages.SingleAsync(x => x.Id == next.Id)).Processed)
            throw new Exception("Rate limit lost frontier");
        async Task<(CrawlRun Run, CrawlPage Page, JobLease Lease)> NewAd(string suffix)
        {
            db.ChangeTracker.Clear(); await db.CrawlDomainThrottles.ExecuteDeleteAsync();
            var j = new QueuedJob { Kind = CrawlHandler.Kind, IdempotencyKey = suffix, Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
            var r = new CrawlRun { SourceId = source.Id, SourceRevision = 1, AccessRevision = 1, JobId = j.Id, MaxPages = 10, MaxDepth = 3 };
            var p = new CrawlPage { RunId = r.Id, Url = "https://divar.ir/v/a/" + suffix, UrlHash = CrawlHandler.Hash("https://divar.ir/v/a/" + suffix) };
            db.QueuedJobs.Add(j); db.CrawlRuns.Add(r); db.CrawlPages.Add(p); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            return (r, p, new JobLease(j.Id, j.LeaseToken!.Value, j.Kind, j.IdempotencyKey, r.Id.ToString(), 1, j.LeaseExpiresAt!.Value));
        }
        var ad = await NewAd("phone1");
        var advertiser = new BrowserAdvertiser("person", "explicit_advertiser_type", ["explicit_person_type"]);
        var phoneResult = new BrowserPreviewResult(new(ad.Page.Url, "Ad", []), new("completed", ["09123456789"], null), [], "phone", advertiser, null, null);
        if (await new DivarAdvertisementCheckpoint(db).CommitAsync(ad.Lease with { Token = Guid.NewGuid() }, ad.Run.Id, ad.Page.Id, phoneResult, default)) throw new Exception("Stale ad lease committed");
        var fakeAd = new FakeAdRunner(phoneResult, null);
        var adHandler = new CrawlHandler(db, new FakePreview(), settings, fakeRunner, fakeAd);
        db.CrawlDomainThrottles.Add(new CrawlDomainThrottle { Host = DivarContactThrottle.Key, NextAllowedAt = DateTimeOffset.UtcNow.AddSeconds(3) });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var started = DateTimeOffset.UtcNow;
        if (!(await adHandler.HandleAsync(ad.Lease, default)).Yielded || fakeAd.Calls != 1) throw new Exception("Ad handler did not yield");
        if (DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(1)) throw new Exception("Contact interval was not respected");
        db.ChangeTracker.Clear();
        if (!(await db.CrawlPages.SingleAsync(x => x.Id == ad.Page.Id)).Processed || await db.SourceAdvertisements.CountAsync() != 1 || await db.Contacts.CountAsync() != 1)
            throw new Exception("Ad checkpoint did not save atomically");
        var chat = await NewAd("chat1");
        fakeAd.Result = new(new(chat.Page.Url, "Chat", []), new("failed", null, "CONTACT_CONTROL_NOT_FOUND"), [], "chat_only", advertiser, null, null);
        if (!(await adHandler.HandleAsync(chat.Lease, default)).Yielded) throw new Exception("Chat-only was not skipped");
        db.ChangeTracker.Clear();
        if (!(await db.CrawlPages.SingleAsync(x => x.Id == chat.Page.Id)).Processed || await db.SourceAdvertisements.CountAsync() != 1) throw new Exception("Chat-only was stored");
        var limited = await NewAd("limited1"); fakeAd.Failure = "BROWSER_RATE_LIMITED";
        await adHandler.HandleAsync(limited.Lease, default); db.ChangeTracker.Clear();
        if ((await db.CrawlPages.SingleAsync(x => x.Id == limited.Page.Id)).Processed || (await db.CrawlRuns.SingleAsync(x => x.Id == limited.Run.Id)).StopReason != "BROWSER_RATE_LIMITED")
            throw new Exception("Ad limit did not preserve frontier");
        var shared = await NewAd("shared1"); fakeAd.Failure = "BROWSER_SHARED_BUDGET_EXHAUSTED";
        await adHandler.HandleAsync(shared.Lease, default); db.ChangeTracker.Clear();
        if ((await db.CrawlPages.SingleAsync(x => x.Id == shared.Page.Id)).Processed || (await db.CrawlRuns.SingleAsync(x => x.Id == shared.Run.Id)).StopReason != "BROWSER_SHARED_BUDGET_EXHAUSTED")
            throw new Exception("Shared budget did not preserve frontier");
        var cooldowns = await db.CrawlDomainThrottles.AsNoTracking().Where(x => x.Host == "divar.ir" || x.Host == DivarContactThrottle.Key).ToListAsync();
        if (cooldowns.Any(x => x.NextAllowedAt > DateTimeOffset.UtcNow.AddMinutes(2))) throw new Exception("Shared budget caused server cooldown");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        var listingJob = new QueuedJob { Kind = CrawlHandler.Kind, IdempotencyKey = "shared-listing", Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        var listingRun = new CrawlRun { SourceId = source.Id, SourceRevision = 1, AccessRevision = 1, JobId = listingJob.Id, MaxPages = 10, MaxDepth = 3 };
        var listingPage = new CrawlPage { RunId = listingRun.Id, Url = "https://divar.ir/s/tehran/a", UrlHash = CrawlHandler.Hash("https://divar.ir/s/tehran/a") };
        db.QueuedJobs.Add(listingJob); db.CrawlRuns.Add(listingRun); db.CrawlPages.Add(listingPage); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var listingLease = new JobLease(listingJob.Id, listingJob.LeaseToken!.Value, listingJob.Kind, listingJob.IdempotencyKey, listingRun.Id.ToString(), 1, listingJob.LeaseExpiresAt!.Value);
        fakeRunner.Error = "LISTING_SHARED_BUDGET_EXHAUSTED"; fakeRunner.Observation = null;
        await handler.HandleAsync(listingLease, default); db.ChangeTracker.Clear();
        if ((await db.CrawlPages.SingleAsync(x => x.Id == listingPage.Id)).Processed || (await db.CrawlRuns.SingleAsync(x => x.Id == listingRun.Id)).StopReason != "LISTING_SHARED_BUDGET_EXHAUSTED") throw new Exception("Listing shared budget lost frontier");
        if (await db.CrawlDomainThrottles.AsNoTracking().AnyAsync(x => x.Host == "divar.ir" && x.NextAllowedAt > DateTimeOffset.UtcNow.AddMinutes(2))) throw new Exception("Listing shared budget caused server cooldown");
        if (!DivarScheduledDiscovery.IsDivarOrigin("https://divar.ir") || !DivarScheduledDiscovery.IsDivarOrigin("https://divar.ir/") || DivarScheduledDiscovery.IsDivarOrigin("https://divar.ir.evil.test/") || DivarScheduledDiscovery.IsDivarOrigin("https://divar.ir/?x=1")) throw new Exception("Divar origin validation");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        db.CrawlSchedules.Add(new CrawlSchedule { SourceId = source.Id, Enabled = true, ListingUrl = "https://divar.ir/s/tehran", IntervalSeconds = 60, ProcessingPerMinute = 1, Revision = 1, NextRunAt = DateTimeOffset.UtcNow.AddMinutes(-20) });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var scheduleQueue = new SqlJobQueue(db);
        if (!await DivarScheduleDispatcher.DispatchOne(db, scheduleQueue, default)) throw new Exception("Due schedule not dispatched");
        db.ChangeTracker.Clear();
        var due = await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        if (due.NextRunAt < DateTimeOffset.UtcNow.AddSeconds(40)) throw new Exception("Missed ticks replayed");
        var scheduledLease = await scheduleQueue.ClaimAsync(DivarScheduledDiscovery.Kind, TimeSpan.FromMinutes(2), true) ?? throw new Exception("Scheduled listing not claimable");
        fakeRunner.Error = null; fakeRunner.Observation = new(["https://divar.ir/v/a/scheduled1"], [], false);
        await new DivarScheduledDiscovery(db, scheduleQueue, fakeRunner).HandleAsync(scheduledLease, default);
        db.ChangeTracker.Clear();
        var indexed = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.SourceId == source.Id && x.ExternalId == "scheduled1");
        if (indexed.Status != "Pending" || indexed.JobId == null) throw new Exception("Scheduled ad not indexed");
        var movedSchedule = await db.CrawlSchedules.SingleAsync(x => x.SourceId == source.Id);
        movedSchedule.ListingUrl = "https://divar.ir/s/iran";
        await db.SaveChangesAsync(); await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        var movedHandler = new DivarScheduledDiscovery(db, scheduleQueue, fakeRunner);
        await movedHandler.HandleAsync(scheduledLease with { Token = Guid.NewGuid() }, default);
        db.ChangeTracker.Clear();
        if ((await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id)).ListingUrl != "https://divar.ir/s/tehran") throw new Exception("Stale discovery lease changed listing");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        await movedHandler.HandleAsync(scheduledLease, default);
        db.ChangeTracker.Clear();
        var moved = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
        if (moved.ListingUrl != "https://divar.ir/s/iran" || moved.JobId != indexed.JobId || await db.CrawlAdvertisementIndex.CountAsync(x => x.ExternalId == "scheduled1") != 1) throw new Exception("Rediscovery did not preserve the pending queue item");
        if (!await scheduleQueue.CompleteAsync(scheduledLease)) throw new Exception("Scheduled listing completion failed");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        var adLease = await scheduleQueue.ClaimAsync(DivarScheduledAdvertisement.Kind, TimeSpan.FromMinutes(2), true) ?? throw new Exception("Scheduled ad not claimable");
        var continuousSchedule = await db.CrawlSchedules.SingleAsync(x => x.SourceId == source.Id);
        continuousSchedule.ContinuousEnabled = true;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var noLongerVisible = new FakeContinuousTransport { MissingAd = true };
        await using (var continuousSql = new DivarContinuousSession((_, _) => Task.FromResult<IDivarContinuousTransport>(noLongerVisible)))
        {
            var continuousSettings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Crawl:ContinuousDivarEnabled"] = "true" }).Build();
            await new DivarScheduledAdvertisement(db, continuousSettings, fakeAd, continuousSql).HandleAsync(adLease, default);
            db.ChangeTracker.Clear();
            var missing = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
            if (missing.Status != "Pending" || missing.LastErrorCode != "CONTINUOUS_AD_NOT_VISIBLE") throw new Exception("Missing visible ad was lost");
            if (!(await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id)).Enabled) throw new Exception("Missing ad stopped schedule");
        }
        continuousSchedule = await db.CrawlSchedules.SingleAsync(x => x.SourceId == source.Id);
        continuousSchedule.ContinuousEnabled = false;
        await db.SaveChangesAsync();
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        // A single ad's unavailable contact must not disable discovery for the entire source.
        fakeAd.Failure = null; fakeAd.Result = new(new(indexed.Url, "Ad", []), new("failed", null, null), [], "unavailable", advertiser, null, null);
        await new DivarScheduledAdvertisement(db, settings, fakeAd).HandleAsync(adLease, default); db.ChangeTracker.Clear();
        due = await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        var unavailable = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
        if (!due.Enabled || unavailable.Status != "NeedsReview" || unavailable.LastErrorCode != "DIVAR_CONTACT_UNAVAILABLE") throw new Exception("Unavailable ad stopped the schedule or was not marked for review");
        if (await db.SourceAdvertisements.AnyAsync(x => x.Url == indexed.Url)) throw new Exception("Unavailable ad was incorrectly saved");
        var reset = await db.CrawlAdvertisementIndex.SingleAsync(x => x.Id == indexed.Id);
        reset.Status = "Pending"; reset.LastErrorCode = null;
        await db.SaveChangesAsync(); await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        fakeAd.Result = new(new(indexed.Url, "Ad", []), new("completed", [], null), [], "unavailable", advertiser, null, null);
        await new DivarScheduledAdvertisement(db, settings, fakeAd).HandleAsync(adLease, default); db.ChangeTracker.Clear();
        due = await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        unavailable = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
        if (!due.Enabled || unavailable.Status != "NeedsReview" || unavailable.LastErrorCode != "DIVAR_CONTACT_UNAVAILABLE") throw new Exception("Empty completed contact stopped schedule or was not marked for review");
        reset = await db.CrawlAdvertisementIndex.SingleAsync(x => x.Id == indexed.Id);
        reset.Status = "Pending"; reset.LastErrorCode = null;
        await db.SaveChangesAsync(); await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        fakeAd.Failure = null; fakeAd.Result = new(new(indexed.Url, "Ad", []), new("failed", null, "CONTACT_RATE_LIMITED"), [], "unavailable", advertiser, null, null);
        var rateResult = await new DivarScheduledAdvertisement(db, settings, fakeAd).HandleAsync(adLease, default); db.ChangeTracker.Clear();
        due = await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        if (rateResult.ErrorCode != "CONTACT_RATE_LIMITED" || due.Enabled || due.LastErrorCode != "CONTACT_RATE_LIMITED" || (await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id)).Status != "Pending") throw new Exception("Rate-limited schedule not stopped safely");
        var rateCooldown = await db.CrawlDomainThrottles.AsNoTracking().Where(x => x.Host == "divar.ir" || x.Host == DivarContactThrottle.Key).ToListAsync();
        if (rateCooldown.Count != 2 || rateCooldown.Any(x => x.NextAllowedAt < DateTimeOffset.UtcNow.AddMinutes(50))) throw new Exception("Rate limit cooldown missing");
        // A permanently invalid observation must not leave the index falsely pending.
        var resume = await db.CrawlSchedules.SingleAsync(x => x.SourceId == source.Id);
        resume.Enabled = true; resume.Revision++; await db.SaveChangesAsync();
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        fakeAd.Result = new(new("https://divar.ir/v/a/other", "Ad", []), new("completed", ["09120000000"], null), [], "phone", advertiser, null, null);
        await new DivarScheduledAdvertisement(db, settings, fakeAd).HandleAsync(adLease, default); db.ChangeTracker.Clear();
        var rejected = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
        if (rejected.Status != "NeedsReview" || rejected.LastErrorCode != "DIVAR_URL_MISMATCH") throw new Exception("Invalid ad left pending");
        var lost = await db.CrawlAdvertisementIndex.SingleAsync(x => x.Id == indexed.Id);
        lost.Status = "Pending"; lost.LastErrorCode = null;
        var terminal = await db.QueuedJobs.SingleAsync(x => x.Id == adLease.Id);
        terminal.Status = QueuedJobStatus.DeadLetter;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await DivarScheduleDispatcher.DispatchOne(db, scheduleQueue, default); db.ChangeTracker.Clear();
        lost = await db.CrawlAdvertisementIndex.AsNoTracking().SingleAsync(x => x.Id == indexed.Id);
        if (lost.Status != "NeedsReview" || lost.LastErrorCode != "QUEUE_TERMINAL") throw new Exception("Terminal ad job left pending");
        // An empty selected category must advance the rotation, but a stale
        // discovery lease must never modify the persisted cursor.
        var emptySource = new DiscoverySource { Name = "empty target test", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved, Revision = 1 };
        var emptyJob = new QueuedJob { Kind = DivarScheduledDiscovery.Kind, IdempotencyKey = "empty-target-test", Status = QueuedJobStatus.Leased, LeaseToken = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        db.DiscoverySources.Add(emptySource); db.QueuedJobs.Add(emptyJob);
        db.SourceAccessSettings.Add(new SourceAccessSetting { SourceId = emptySource.Id, Revision = 1, Mode = "BrowserSession" });
        db.CrawlSchedules.Add(new CrawlSchedule { SourceId = emptySource.Id, Enabled = true, ListingUrl = "https://divar.ir/s/iran", TargetUrlsJson = "[\"https://divar.ir/s/iran\",\"https://divar.ir/s/tehran\"]", Revision = 1, TargetCursor = 0 });
        await db.SaveChangesAsync(); await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        var emptyLease = new JobLease(emptyJob.Id, emptyJob.LeaseToken!.Value, emptyJob.Kind, emptyJob.IdempotencyKey, $"{emptySource.Id:N}:1", 1, emptyJob.LeaseExpiresAt!.Value);
        var emptyRunner = new FakeListingRunner(null, "LISTING_NO_VISIBLE_LINKS");
        var emptyHandler = new DivarScheduledDiscovery(db, scheduleQueue, emptyRunner);
        await emptyHandler.HandleAsync(emptyLease with { Token = Guid.NewGuid() }, default); db.ChangeTracker.Clear();
        if ((await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == emptySource.Id)).TargetCursor != 0) throw new Exception("Stale empty listing advanced rotation");
        await db.CrawlDomainThrottles.ExecuteDeleteAsync(); db.ChangeTracker.Clear();
        await emptyHandler.HandleAsync(emptyLease, default); db.ChangeTracker.Clear();
        if ((await db.CrawlSchedules.AsNoTracking().SingleAsync(x => x.SourceId == emptySource.Id)).TargetCursor != 1) throw new Exception("Empty listing blocked rotation");
        Console.WriteLine("Divar checkpoint SQL checks passed");
    }
    finally { await db.Database.EnsureDeletedAsync(); }
}

sealed class FakeListingRunner(DivarListingObservation? observation, string? error) : IDivarListingRunner
{
    public DivarListingObservation? Observation = observation;
    public string? Error = error;
    public int Calls;
    public Task<(DivarListingObservation? Observation, string? Error)> Observe(Guid sourceId, string url, CancellationToken ct)
    { Calls++; return Task.FromResult((Observation, Error)); }
}

sealed class FakeContinuousTransport : IDivarContinuousTransport
{
    public List<string> Operations { get; } = [];
    public bool Challenge;
    public bool MissingAd;
    public bool MalformedAd;
    public bool Disposed;
    public Task<JsonDocument> ExecuteAsync(string operation, string? url, bool revealContact, CancellationToken ct)
    {
        Operations.Add(operation);
        var response = Challenge ? """{"status":"failed","error_code":"BROWSER_ACCESS_CHALLENGE"}""" : operation == "preflight" ? JsonSerializer.Serialize(new { status = "completed", visible = !MissingAd }) : operation == "ad" && MalformedAd ? """{"status":"completed"}""" : operation == "ad"
            ? """{"status":"completed","auth_status":"unknown","http_status":200,"observation":{"source_url":"https://divar.ir/v/a/id","title":"Ad","phones":[]},"contact_result":{"status":"completed","phones":[]},"contact_state":"chat_only","advertiser":{"kind":"unknown","reason":"no_explicit_evidence","evidence":[]}}"""
            : """{"status":"completed","coverage":"visible_only","may_be_truncated":false,"links":{"advertisements":["https://divar.ir/v/a/id"],"listings":[]}}""";
        return Task.FromResult(JsonDocument.Parse(response));
    }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

sealed class FakePreview : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct) => throw new Exception("Unexpected public fetch");
}

sealed class FakeAdRunner(BrowserPreviewResult? result, string? failure) : IDivarAdRunner
{
    public BrowserPreviewResult? Result = result;
    public string? Failure = failure;
    public int Calls;
    public Task<BrowserPreviewResult?> Observe(Guid sourceId, string url, CancellationToken ct)
    {
        Calls++;
        if (Failure is not null) throw new BrowserPreviewFailure(Failure);
        return Task.FromResult(Result);
    }
}

sealed class TestEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "EllamAPI";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public string EnvironmentName { get; set; } = "Development";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
