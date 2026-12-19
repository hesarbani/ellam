using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using EllamAPI;
using Microsoft.Extensions.Configuration;

var dirtyObservation = new PreviewObservation("https://example.com/business", "Business", ["not-a-phone", "۰۹۱۲۳۴۵۶۷۸۹"], "Clinic", "unknown", "requires_policy_check", BusinessName: "Business", Website: "javascript:alert(1)", Email: "invalid-email", Address: " Valid address ", Latitude: 200, Longitude: 51);
var cleanedBusiness = DiscoveryOrganizationEnrichment.Create("Business", "https://example.com/business", Guid.NewGuid(), dirtyObservation, null) ?? throw new Exception("A malformed optional field discarded a valid business.");
if (cleanedBusiness.BusinessPhone != "09123456789" || cleanedBusiness.Address != "Valid address" || cleanedBusiness.Website is not null || cleanedBusiness.Email is not null || cleanedBusiness.Latitude is not null || cleanedBusiness.Longitude is not null) throw new Exception("Invalid independent observations were not rejected individually.");
cleanedBusiness.Address = "User-edited";
DiscoveryOrganizationEnrichment.FillMissing(cleanedBusiness, dirtyObservation with { Address = "Crawler address" }, null);
if (cleanedBusiness.Address != "User-edited") throw new Exception("Crawler overwrote user-edited data.");

if (CrawlHandler.RequestIntervalSeconds(null) != 3) throw new Exception("Default crawl interval changed.");
foreach (var (value, expected) in new[] { ("0", 0), ("9", 9), ("-1", 0), ("301", 300) })
{
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Crawl:RequestIntervalSeconds"] = value }).Build();
    if (CrawlHandler.RequestIntervalSeconds(config) != expected) throw new Exception("Invalid crawl request interval.");
}
var hostConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
    ["Crawl:RequestIntervalSeconds"] = "3", ["Crawl:HostIntervals:avval.ir"] = "30"
}).Build();
if (CrawlHandler.RequestIntervalSeconds(hostConfig, "AVVAL.IR") != 30 || CrawlHandler.RequestIntervalSeconds(hostConfig, "other.example") != 3)
    throw new Exception("Per-host crawl interval or fallback failed.");

var iranLinks = Enumerable.Range(1, 25).Select(i => new PreviewLink("menu", $"https://iran-tejarat.com/Menu{i}/Menu{i}.html"))
    .Concat([new PreviewLink("advert", "https://iran-tejarat.com/Ads1813/2650029.html"), new PreviewLink("duplicate", "https://iran-tejarat.com/Ads1813/2650029.html"), new PreviewLink("outside", "https://other.example/Ads1813/999.html"), new PreviewLink("category", "https://iran-tejarat.com/Ads1813/Sub1813.html?page=2")]).ToArray();
var iranPreview = new PreviewObservation("https://iran-tejarat.com/Cat13/13.html", "directory", [], null, "unknown", "requires_policy_check", iranLinks);
var chosen = CrawlHandler.SelectFrontier(iranPreview, "https://iran-tejarat.com/", new HashSet<string>(), 50);
if (chosen[0] != "https://iran-tejarat.com/Ads1813/2650029.html" || !chosen.Contains("https://iran-tejarat.com/Ads1813/Sub1813.html?page=2") || chosen.Any(x => x.Contains("other.example")) || chosen.Count(x => x.Contains("2650029")) != 1) throw new Exception("Iran advertisement/directory prioritization or origin restriction failed.");
var alreadySeen = new HashSet<string>(iranLinks.Take(25).Select(x => CrawlHandler.Hash(x.Url)), StringComparer.Ordinal);
var remaining = CrawlHandler.SelectFrontier(iranPreview, "https://iran-tejarat.com/", alreadySeen, 2);
if (remaining.Count != 2 || !remaining.Any(x => x.Contains("2650029")) || !remaining.Any(x => x.Contains("Sub1813"))) throw new Exception("Previously seen links consumed frontier quota.");
var broadLinks = Enumerable.Range(1, 300).Select(i => new PreviewLink("", $"https://example.com/page/{i}")).ToArray();
var broad = new PreviewObservation("https://example.com/", "", [], null, "unknown", "requires_policy_check", broadLinks);
if (CrawlHandler.SelectFrontier(broad, "https://example.com/", new HashSet<string>(), int.MaxValue, true).Count != 300) throw new Exception("Full crawl truncated the frontier.");
var withProfileLinks = broad with { ProfileLinkValues = new() { ["detail_link"] = [new PreviewLink("", "https://example.com/doctor/1"), new PreviewLink("", "https://evil.example/doctor/2"), new PreviewLink("", "https://example.com/doctor/1#fragment")] } };
var profileFrontier = CrawlHandler.SelectFrontier(withProfileLinks, "https://example.com/", new HashSet<string>(), 1);
if (profileFrontier.Count != 1 || profileFrontier[0] != "https://example.com/doctor/1") throw new Exception("Profile link prioritization or origin check failed.");

var sqlServer = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
args = args.Where(a => a != "--localdb").ToArray();
// All fixture fetches are in-memory. Policy and persistent cooldown checks are separate.
var fixtureConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
    ["Crawl:RequestIntervalSeconds"] = "0"
}).Build();
CrawlHandler Handler(EllamDbContext context, IDiscoveryPreview preview) => new(context,preview,fixtureConfig);
var database = "EllamCrawlTest_" + Guid.NewGuid().ToString("N");
var connection = $"Server={sqlServer};Database={database};Trusted_Connection=True;TrustServerCertificate=True";
try
{
    await using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
    await db.Database.MigrateAsync();
    await DomainRequestThrottle.RetryPolicyAsync(db, "DEFER.example.", 900, default);
    await using (var restarted = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options))
    {
        await DomainRequestThrottle.RetryPolicyAsync(restarted, "defer.example", 1, default);
        await DomainRequestThrottle.RetryPolicyAsync(restarted, "other.example", null, default);
        try {
            await DomainRequestThrottle.RetryPolicyAsync(restarted, "defer.example", null, default);
            throw new Exception("Lost Retry-After across sessions.");
        } catch (DiscoveryPreviewException e) when (e.FailureCode == "SOURCE_RETRY_AFTER") { }
        var hold = await restarted.CrawlDomainThrottles.SingleAsync();
        if (hold.NextAllowedAt < DateTimeOffset.UtcNow.AddMinutes(10)) throw new Exception("A shorter retry replaced the existing delay.");
    }
    // Reproduce concurrent crawls that discover different, previously unseen
    // businesses while their SERIALIZABLE checkpoint transactions overlap.
    var concurrentSources = new[] {
        new DiscoverySource { Name = "Concurrent A", BaseUrl = "https://a.example/", Status = SourceReviewStatus.Approved },
        new DiscoverySource { Name = "Concurrent B", BaseUrl = "https://b.example/", Status = SourceReviewStatus.Approved }
    };
    db.DiscoverySources.AddRange(concurrentSources);
    await db.SaveChangesAsync();
    var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var reads = 0;
    async Task ConcurrentInsert(DiscoverySource s)
    {
        await using var other = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
        await using var tx = await other.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (Interlocked.Increment(ref reads) == 2) bothRead.SetResult();
        await bothRead.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await CrawlHandler.AcquireOrganizationCheckpointLock(other, default);
        var url = s.BaseUrl + "business";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(url));
        var found = await other.Organizations.SingleOrDefaultAsync(x => x.SourceId == s.Id && EF.Property<byte[]>(x, "SourceUrlHash") == hash && x.SourceUrl == url);
        if (found is not null) throw new Exception("Unexpected organization in empty test database.");
        await Task.Delay(150);
        other.Organizations.Add(new Organization { Name = s.Name, SourceId = s.Id, SourceUrl = url });
        await other.SaveChangesAsync();
        await tx.CommitAsync();
    }
    await Task.WhenAll(concurrentSources.Select(ConcurrentInsert));
    var concurrentIds = concurrentSources.Select(x => x.Id).ToArray();
    await db.Organizations.Where(x => x.SourceId != null && concurrentIds.Contains(x.SourceId.Value)).ExecuteDeleteAsync();
    db.DiscoverySources.RemoveRange(concurrentSources);
    await db.SaveChangesAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://example.com/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(source); await db.SaveChangesAsync();
    db.BusinessAiAutomationSettings.Add(new BusinessAiAutomationSetting { SourceId = source.Id, Enabled = true, Provider = "Ollama", Model = "fixture", Revision = 1, UpdatedBy = "test" });
    await db.SaveChangesAsync();
    var run = new CrawlRun { SourceId = source.Id, SourceRevision = source.Revision, MaxPages = 3, MaxDepth = 2 };
    var queue = new SqlJobQueue(db);
    run.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, run.Id.ToString("N"), run.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(run); db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = source.BaseUrl, UrlHash = CrawlHandler.Hash(source.BaseUrl), Depth = 0 }); await db.SaveChangesAsync();
    var lease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("No job lease.");
    var fake = new FixturePreview();
    var handler = Handler(db, fake);
    var result = await handler.HandleAsync(lease, default);
    if (result.Failure is not null) throw new Exception("Crawl handler failed.");
    db.ChangeTracker.Clear();
    var savedRun = await db.CrawlRuns.SingleAsync(x => x.Id == run.Id);
    if (savedRun.Status != "Completed" || savedRun.ProcessedPages != 2 || savedRun.FoundBusinesses != 1) throw new Exception("Crawl run counts are incorrect.");
    var aiJobs = await db.QueuedJobs.AsNoTracking().Where(x => x.Kind == BusinessAiHandler.Kind).ToListAsync();
    if (aiJobs.Count != 1 || aiJobs[0].Payload.Contains("Fixture business")) throw new Exception("AI job was not atomically queued or included page contents.");
    var aiLease = await queue.ClaimAsync(BusinessAiHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("AI lease missing.");
    var policy = await db.BusinessAiAutomationSettings.SingleAsync(x => x.SourceId == source.Id);
    policy.Enabled = false; policy.Revision++;
    await db.SaveChangesAsync();
    var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
    var revoked = await new BusinessAiHandler(db, fake, new AiSettingsStore(config)).HandleAsync(aiLease, default);
    if (revoked.Failure is not null || await db.BusinessAiSuggestions.AnyAsync()) throw new Exception("Revoked policy allowed AI results.");
    var business = await db.Organizations.SingleAsync();
    if (business.Name != "Fixture business" || business.SourceId != source.Id || business.CategoryId is null || business.Latitude != 35.6 || business.Longitude != 51.4) throw new Exception("Business or provenance is incorrect.");
    if (await db.OrganizationPhones.CountAsync(x => x.OrganizationId == business.Id) != 2) throw new Exception("Multiple observed phones were not stored.");
    if (await db.Set<ExtractedEntity>().CountAsync() != 1 || await db.Set<ExtractedFieldObservation>().CountAsync() != 1) throw new Exception("Structured evidence was not persisted with the crawl checkpoint.");
    if (await db.SourceCategories.CountAsync() != 2 || await db.BusinessCategories.CountAsync() != 2) throw new Exception("Category path was not persisted.");
    if ((await handler.HandleAsync(lease, default)).Failure is not null || await db.Organizations.CountAsync() != 1) throw new Exception("Replay was not idempotent.");
    var edited = await db.Organizations.SingleAsync();
    edited.Address = "User-edited address";
    edited.BusinessPhone = "09120000000";
    edited.Website = null;
    await db.SaveChangesAsync();
    if (!await queue.CompleteAsync(lease)) throw new Exception("Could not complete fixture job.");
    // Authenticated modes must fail closed until every crawler fetch path carries
    // credentials safely. Confirm the job is fenced, no page was fetched or
    // indexed, and its pending frontier is retained for operator review.
    var secureSource = new DiscoverySource { Name = "Authenticated fixture", BaseUrl = "https://private.example/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(secureSource);
    db.SourceAccessSettings.Add(new SourceAccessSetting { SourceId = secureSource.Id, Mode = "BearerToken" });
    var secureRun = new CrawlRun { SourceId = secureSource.Id, SourceRevision = secureSource.Revision, MaxPages = 1, MaxDepth = 0 };
    secureRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, secureRun.Id.ToString("N"), secureRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(secureRun);
    db.CrawlPages.Add(new CrawlPage { RunId = secureRun.Id, Url = secureSource.BaseUrl, UrlHash = CrawlHandler.Hash(secureSource.BaseUrl) });
    await db.SaveChangesAsync();
    var secureLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Authenticated fixture lease missing.");
    var fetchCalled = false;
    var forbiddenFetch = new FixturePreview(beforeReturn: () => { fetchCalled = true; return Task.CompletedTask; });
    var secureResult = await Handler(db, forbiddenFetch).HandleAsync(secureLease, default);
    db.ChangeTracker.Clear();
    var secureSaved = await db.CrawlRuns.SingleAsync(x => x.Id == secureRun.Id);
    if (secureResult.Failure is not null || fetchCalled || secureSaved.Status != "Stopped" || secureSaved.StopReason != "SOURCE_ACCESS_CHANGED" || secureSaved.CompletedAt is null || secureSaved.ProcessedPages != 0 || !await db.CrawlPages.AnyAsync(x => x.RunId == secureRun.Id && !x.Processed) || await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == secureRun.Id))
        throw new Exception("Authenticated source did not stop safely before fetching.");
    if (!await queue.CompleteAsync(secureLease)) throw new Exception("Authenticated fixture completion failed.");
    async Task<(CrawlRun, JobLease)> NewRun()
    {
        var next = new CrawlRun { SourceId = source.Id, SourceRevision = source.Revision, MaxPages = 3, MaxDepth = 2 };
        next.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, next.Id.ToString("N"), next.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(next); db.CrawlPages.Add(new CrawlPage { RunId = next.Id, Url = source.BaseUrl, UrlHash = CrawlHandler.Hash(source.BaseUrl) }); await db.SaveChangesAsync();
        return (next, await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Test run was not claimable."));
    }
    var (interrupted, oldLease) = await NewRun();
    try { await Handler(db, new FixturePreview(abortOnDetail: true)).HandleAsync(oldLease, default); throw new Exception("Cancellation did not interrupt crawl."); }
    catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    if (await db.CrawlPages.CountAsync(x => x.RunId == interrupted.Id && x.Processed) != 1) throw new Exception("Checkpoint before interruption not preserved.");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [LeaseExpiresAt]=DATEADD(second,-1,SYSDATETIMEOFFSET()) WHERE [Id]={oldLease.Id}");
    _ = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true);
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [AvailableAt]=DATEADD(second,-1,SYSDATETIMEOFFSET()) WHERE [Id]={oldLease.Id}");
    var recoveredLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Recovery lease missing.");
    if (await queue.CompleteAsync(oldLease)) throw new Exception("Stale lease completed recovered job.");
    await Handler(db, new FixturePreview()).HandleAsync(recoveredLease, default);
    db.ChangeTracker.Clear();
    var resumed = await db.CrawlRuns.SingleAsync(x => x.Id == interrupted.Id);
    if (resumed.Status != "Completed" || resumed.ProcessedPages != 2 || await db.Organizations.CountAsync() != 1) throw new Exception("Restart recovery or deduplication failed.");
    if (await db.Set<ExtractedEntity>().CountAsync() != 1 || await db.Set<ExtractedFieldObservation>().CountAsync() != 1) throw new Exception("Structured evidence was duplicated on recovery.");
    if (await db.IndexedSourcePages.CountAsync(x => x.SourceId == source.Id) != 2) throw new Exception("Recrawl duplicated indexed pages.");
    var enriched = await db.Organizations.SingleAsync();
    if (enriched.Address != "User-edited address" || enriched.Website != "https://fixture.example/") throw new Exception("Recrawl did not preserve manual data and fill missing website.");
    enriched.Website = null; enriched.City = ""; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    var localPages = new StoredPages(db, fixtureConfig);
    var snapshot = await localPages.Read(source.Id, enriched.SourceUrl, default);
    if (snapshot.Observation.BusinessName != enriched.Name) throw new Exception("Crawler snapshot mismatch.");
    try { await localPages.Read(Guid.NewGuid(), enriched.SourceUrl, default); throw new Exception("Wrong source accepted."); }
    catch (DiscoveryPreviewException) { }
    var refreshed = await OrganizationRefreshEndpoint.Handle(enriched.Id, db, localPages, default);
    if (refreshed is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Direct refresh failed.");
    db.ChangeTracker.Clear(); var direct = await db.Organizations.SingleAsync();
    if (direct.Address != "User-edited address" || direct.Website != "https://fixture.example/" || direct.City != "Fixture city") throw new Exception("Direct refresh lost manual data or failed to fill missing fields.");
    if (direct.BusinessPhone != "09120000000" || await db.OrganizationPhones.CountAsync(x => x.OrganizationId == direct.Id) != 2) throw new Exception("Refresh overwrote manual phone or duplicated observed numbers.");
    var previousCategory = direct.Category; var previousCategoryId = direct.CategoryId; var previousAutoCategory = direct.AutoCategorySourceId;
    direct.Category = ""; direct.CategoryId = null; direct.AutoCategorySourceId = null; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    if (await OrganizationRefreshEndpoint.Handle(direct.Id, db, new FixturePreview(), default) is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Category refresh failed.");
    db.ChangeTracker.Clear(); direct = await db.Organizations.SingleAsync();
    if (direct.CategoryId is null || direct.Category != "Fixture child" || direct.AutoCategorySourceId is null || !await db.SourceCategories.AnyAsync(x => x.Id == direct.AutoCategorySourceId && x.SourceId == source.Id && x.CategoryId == direct.CategoryId)) throw new Exception("Refreshed category lost its automatic source provenance.");
    direct.Category = ""; direct.CategoryId = null; direct.AutoCategorySourceId = null; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    var conflictingCategory = new PreviewObservation(direct.SourceUrl, "Fixture", [], "Different category", "unknown", "requires_policy_check", BusinessName: direct.Name, IsBusinessDetail: true, CategoryPaths: [[new("Fixture parent", null), new("Fixture child", null)]]);
    if (await OrganizationRefreshEndpoint.Handle(direct.Id, db, new ObservationFixturePreview(conflictingCategory), default) is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Conflicting category refresh failed.");
    db.ChangeTracker.Clear(); direct = await db.Organizations.SingleAsync();
    if (direct.CategoryId is not null || !string.IsNullOrEmpty(direct.Category) || direct.AutoCategorySourceId is not null) throw new Exception("Conflicting category was automatically assigned.");
    direct.Category = previousCategory; direct.CategoryId = previousCategoryId; direct.AutoCategorySourceId = previousAutoCategory; await db.SaveChangesAsync();
    var phonesPage = await OrganizationPhoneEndpoints.List(direct.Id, 1, 1, db, default);
    var phonesJson = System.Text.Json.JsonSerializer.SerializeToElement(((IValueHttpResult)phonesPage).Value);
    if (phonesJson.GetProperty("total").GetInt32() != 3 || phonesJson.GetProperty("items")[0].GetProperty("Origin").GetString() != "Legacy") throw new Exception("Legacy phone or phone pagination missing.");
    if (OrganizationPhoneObservations.Normalize("+۹۸ (۲۱) ۱۲۳۴-۵۶۷۸") != "+982112345678" || OrganizationPhoneObservations.Normalize("1234567x99") is not null) throw new Exception("Phone normalization is unsafe.");
    var changedSourcePreview = new FixturePreview(beforeReturn: async () => { await using var other = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options); var item = await other.DiscoverySources.SingleAsync(x => x.Id == source.Id); item.Status = SourceReviewStatus.Suspended; item.Revision++; await other.SaveChangesAsync(); });
    db.ChangeTracker.Clear();
    var rejected = await OrganizationRefreshEndpoint.Handle(direct.Id, db, changedSourcePreview, default);
    if (rejected is not IStatusCodeHttpResult { StatusCode: 409 }) throw new Exception("Direct refresh accepted source changed during fetch.");
    db.ChangeTracker.Clear(); var restored = await db.DiscoverySources.SingleAsync(x => x.Id == source.Id); restored.Status = SourceReviewStatus.Approved; restored.Revision = source.Revision; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    if (!await queue.CompleteAsync(recoveredLease)) throw new Exception("Could not complete recovered job.");
    var (suspended, suspensionLease) = await NewRun();
    var suspendPreview = new FixturePreview(beforeReturn: async () => { await using var other = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options); var current = await other.DiscoverySources.SingleAsync(x => x.Id == source.Id); current.Status = SourceReviewStatus.Suspended; current.Revision++; await other.SaveChangesAsync(); });
    await Handler(db, suspendPreview).HandleAsync(suspensionLease, default);
    db.ChangeTracker.Clear();
    if ((await db.CrawlRuns.SingleAsync(x => x.Id == suspended.Id)).Status != "Stopped" || await db.Organizations.CountAsync() != 1) throw new Exception("Suspended source accepted a result.");
    var iran = new DiscoverySource { Name = "Iran fixture", BaseUrl = "https://iran-tejarat.com/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(iran); await db.SaveChangesAsync();
    var iranRun = new CrawlRun { SourceId = iran.Id, SourceRevision = iran.Revision, MaxPages = 2, MaxDepth = 1 };
    iranRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, iranRun.Id.ToString("N"), iranRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(iranRun); db.CrawlPages.Add(new CrawlPage { RunId = iranRun.Id, Url = iran.BaseUrl, UrlHash = CrawlHandler.Hash(iran.BaseUrl) }); await db.SaveChangesAsync();
    var iranLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Iran job was not claimed.");
    await Handler(db, new IranFixturePreview()).HandleAsync(iranLease, default);
    db.ChangeTracker.Clear();
    if (!await db.Organizations.AnyAsync(x => x.SourceId == iran.Id && x.SourceUrl == "https://iran-tejarat.com/Ads1813/2650029.html")) throw new Exception("Iran advertisement not prioritized and persisted.");
    if (!await queue.CompleteAsync(iranLease)) throw new Exception("Could not complete Iran fixture.");
    var asnaf = new DiscoverySource { Name = "Asnaf fixture", BaseUrl = "https://asnafyab.ir/", Status = SourceReviewStatus.Approved };
    var c1 = new BusinessCategory { Name = "Unique category" }; var c2 = new BusinessCategory { Name = "Other category" };
    db.DiscoverySources.Add(asnaf); db.BusinessCategories.AddRange(c1, c2); await db.SaveChangesAsync();
    db.SourceCategories.AddRange(new SourceCategory { SourceId = asnaf.Id, CategoryId = c1.Id, Name = c1.Name, CategoryUrl = "https://asnafyab.ir/job/list/1", EvidenceUrl = asnaf.BaseUrl }, new SourceCategory { SourceId = asnaf.Id, CategoryId = c2.Id, Name = c2.Name, CategoryUrl = "https://asnafyab.ir/job/list/2", EvidenceUrl = asnaf.BaseUrl });
    var asnafRun = new CrawlRun { SourceId = asnaf.Id, SourceRevision = asnaf.Revision, MaxPages = 4, MaxDepth = 1 };
    asnafRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, asnafRun.Id.ToString("N"), asnafRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(asnafRun);
    foreach (var listing in new[] { "https://asnafyab.ir/job/list/1", "https://asnafyab.ir/job/list/2" }) db.CrawlPages.Add(new CrawlPage { RunId = asnafRun.Id, Url = listing, UrlHash = CrawlHandler.Hash(listing), Depth = 0 });
    await db.SaveChangesAsync();
    var asnafLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Asnaf job was not claimed.");
    await Handler(db, new AsnafCategoryFixturePreview()).HandleAsync(asnafLease, default);
    db.ChangeTracker.Clear();
    var categorized = await db.Organizations.SingleAsync(x => x.SourceUrl == "https://asnafyab.ir/111");
    var ambiguous = await db.Organizations.SingleAsync(x => x.SourceUrl == "https://asnafyab.ir/222");
    if (categorized.CategoryId != c1.Id || ambiguous.CategoryId is not null || !(await db.CrawlPages.SingleAsync(x => x.RunId == asnafRun.Id && x.Url == ambiguous.SourceUrl)).CategoryAmbiguous) throw new Exception("Listing category provenance or conflict handling failed.");
    if (!await queue.CompleteAsync(asnafLease)) throw new Exception("Could not complete Asnaf fixture.");
    var firstSourceCategory = await db.SourceCategories.SingleAsync(x => x.SourceId == asnaf.Id && x.CategoryId == c1.Id);
    var conflictRun = new CrawlRun { SourceId = asnaf.Id, SourceRevision = asnaf.Revision, MaxPages = 4, MaxDepth = 1 };
    conflictRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, conflictRun.Id.ToString("N"), conflictRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(conflictRun);
    db.CrawlPages.Add(new CrawlPage { RunId = conflictRun.Id, Url = "https://asnafyab.ir/job/list/2", UrlHash = CrawlHandler.Hash("https://asnafyab.ir/job/list/2") });
    foreach (var target in new[] { "333", "444" }) {
        var targetUrl = "https://asnafyab.ir/" + target;
        db.CrawlPages.Add(new CrawlPage { RunId = conflictRun.Id, Url = targetUrl, UrlHash = CrawlHandler.Hash(targetUrl), Depth = 1, Processed = true, SourceCategoryId = firstSourceCategory.Id });
        db.Organizations.Add(new Organization { Name = target, SourceId = asnaf.Id, SourceUrl = targetUrl, CategoryId = c1.Id, Category = c1.Name, AutoCategorySourceId = target == "333" ? firstSourceCategory.Id : null });
    }
    await db.SaveChangesAsync();
    var conflictLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Conflict job was not claimed.");
    await Handler(db, new AsnafLaterConflictPreview()).HandleAsync(conflictLease, default);
    db.ChangeTracker.Clear();
    var automatic = await db.Organizations.SingleAsync(x => x.SourceUrl == "https://asnafyab.ir/333");
    var manual = await db.Organizations.SingleAsync(x => x.SourceUrl == "https://asnafyab.ir/444");
    if (automatic.CategoryId is not null || automatic.AutoCategorySourceId is not null || automatic.Category != "") throw new Exception("Conflicting later evidence did not remove the automatic category.");
    if (manual.CategoryId != c1.Id || manual.Category != c1.Name) throw new Exception("Conflicting later evidence overwrote a manual category.");
    if (!await queue.CompleteAsync(conflictLease)) throw new Exception("Could not complete conflict fixture.");
    var ongoing = new CrawlRun { SourceId = asnaf.Id, SourceRevision = asnaf.Revision, Status = "Running", MaxPages = 20, MaxDepth = 1 };
    ongoing.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, ongoing.Id.ToString("N"), ongoing.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(ongoing);
    const string backlogUrl = "https://asnafyab.ir/555";
    db.Organizations.Add(new Organization { Name = "backlog", SourceId = asnaf.Id, SourceUrl = backlogUrl });
    db.CrawlPages.Add(new CrawlPage { RunId = ongoing.Id, Url = backlogUrl, UrlHash = CrawlHandler.Hash(backlogUrl), Depth = 1, Processed = true, SourceCategoryId = firstSourceCategory.Id });
    foreach (var i in Enumerable.Range(1, 11)) { var target = $"https://asnafyab.ir/job/list/{1000 + i}"; db.CrawlPages.Add(new CrawlPage { RunId = ongoing.Id, Url = target, UrlHash = CrawlHandler.Hash(target), Depth = 1 }); }
    await db.SaveChangesAsync();
    var ongoingLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Ongoing job was not claimed.");
    var yieldedOngoing = await Handler(db, new AsnafLaterConflictPreview()).HandleAsync(ongoingLease, default);
    db.ChangeTracker.Clear();
    var backlog = await db.Organizations.SingleAsync(x => x.SourceUrl == backlogUrl);
    if (!yieldedOngoing.Yielded || backlog.CategoryId != c1.Id || backlog.AutoCategorySourceId != firstSourceCategory.Id || !(await db.CrawlPages.AnyAsync(x => x.RunId == ongoing.Id && !x.Processed))) throw new Exception("Ongoing crawl did not apply existing category evidence before completion.");
    if (!await queue.CompleteAsync(ongoingLease)) throw new Exception("Could not complete ongoing fixture.");
    var fullSource = new DiscoverySource { Name = "Full fixture", BaseUrl = "https://example.com/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(fullSource); await db.SaveChangesAsync();
    async Task<(CrawlRun, JobLease)> NewSitemapRun(bool optional)
    {
        var item = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, MaxPages = 0 };
        item.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, item.Id.ToString("N"), item.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(item); db.CrawlPages.Add(new CrawlPage { RunId = item.Id, Url = fullSource.BaseUrl, UrlHash = CrawlHandler.Hash(fullSource.BaseUrl) });
        db.CrawlSitemaps.Add(new CrawlSitemap { RunId = item.Id, Url = "https://example.com/sitemap.xml", UrlHash = CrawlHandler.Hash("https://example.com/sitemap.xml"), OptionalProbe = optional });
        await db.SaveChangesAsync();
        return (item, (await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true)) ?? throw new Exception("Sitemap lease missing."));
    }
    foreach (var code in new[] { 301, 404, 403, 429 })
    {
        var (item, sitemapLease) = await NewSitemapRun(true);
        try { await Handler(db, new SitemapFixturePreview(code)).HandleAsync(sitemapLease, default); } catch (OperationCanceledException) when (code is 301 or 404) { }
        db.ChangeTracker.Clear();
        var state = await db.CrawlRuns.SingleAsync(x => x.Id == item.Id);
        var map = await db.CrawlSitemaps.SingleAsync(x => x.RunId == item.Id);
        if (code is 301 or 404 ? !map.Completed || state.Status == "Stopped" : state.Status != "Stopped" || state.StopReason != $"SITEMAP_HTTP_{code}" || map.Completed) throw new Exception("Sitemap HTTP handling failed.");
        if (!await queue.CompleteAsync(sitemapLease)) throw new Exception("Sitemap fixture completion failed.");
    }
    var (invalidOptionalRun, invalidOptionalLease) = await NewSitemapRun(true);
    try { await Handler(db, new SitemapFixturePreview(failure: "SITEMAP_INVALID_OR_UNAVAILABLE")).HandleAsync(invalidOptionalLease, default); } catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    var invalidOptionalState = await db.CrawlRuns.SingleAsync(x => x.Id == invalidOptionalRun.Id);
    if (invalidOptionalState.Status == "Stopped" || invalidOptionalState.StopReason != "SITEMAP_COVERAGE_INCOMPLETE" || !await db.CrawlSitemaps.AnyAsync(x => x.RunId == invalidOptionalRun.Id && x.Completed)) throw new Exception("Optional invalid sitemap did not continue with incomplete coverage.");
    if (!await queue.CompleteAsync(invalidOptionalLease)) throw new Exception("Optional invalid sitemap fixture completion failed.");
    var (optionalParentRun, optionalParentLease) = await NewSitemapRun(true);
    try { await Handler(db, new SitemapFixturePreview(interruptSecondBatch: true)).HandleAsync(optionalParentLease, default); } catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    if (!await db.CrawlSitemaps.AnyAsync(x => x.RunId == optionalParentRun.Id && x.Url.EndsWith("child.xml") && x.OptionalProbe)) throw new Exception("Optional sitemap descendants lost their provenance.");
    if (!await queue.CompleteAsync(optionalParentLease)) throw new Exception("Optional child fixture completion failed.");
    var incomplete = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, MaxPages = 0, FailedPages = 1 };
    incomplete.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, incomplete.Id.ToString("N"), incomplete.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(incomplete); await db.SaveChangesAsync();
    var incompleteLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Incomplete lease missing.");
    await Handler(db, new SitemapFixturePreview()).HandleAsync(incompleteLease, default);
    db.ChangeTracker.Clear();
    var incompleteState = await db.CrawlRuns.SingleAsync(x => x.Id == incomplete.Id);
    if (incompleteState.Status != "Stopped" || incompleteState.StopReason != "PAGE_COVERAGE_INCOMPLETE") throw new Exception("Failed pages were reported as complete.");
    if (!await queue.CompleteAsync(incompleteLease)) throw new Exception("Incomplete fixture completion failed.");
    var (explicitRedirectRun, explicitRedirectLease) = await NewSitemapRun(false);
    await Handler(db, new SitemapFixturePreview(301)).HandleAsync(explicitRedirectLease, default);
    db.ChangeTracker.Clear();
    if ((await db.CrawlRuns.SingleAsync(x => x.Id == explicitRedirectRun.Id)).StopReason != "SITEMAP_HTTP_301") throw new Exception("Explicit sitemap redirect was silently ignored.");
    if (!await queue.CompleteAsync(explicitRedirectLease)) throw new Exception("Explicit sitemap fixture completion failed.");
    var (sitemapRun, firstSitemapLease) = await NewSitemapRun(false);
    try { await Handler(db, new SitemapFixturePreview(interruptSecondBatch: true)).HandleAsync(firstSitemapLease, default); throw new Exception("Sitemap checkpoint was not interrupted."); } catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    var checkpoint = await db.CrawlSitemaps.SingleAsync(x => x.RunId == sitemapRun.Id && x.Url.EndsWith("sitemap.xml"));
    if (checkpoint.Offset != 1 || checkpoint.DocumentSha256 != new string('a', 64) || await db.CrawlSitemaps.CountAsync(x => x.RunId == sitemapRun.Id) != 2) throw new Exception("Sitemap checkpoint was not persisted atomically.");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [LeaseExpiresAt]=DATEADD(second,-1,SYSDATETIMEOFFSET()) WHERE [Id]={firstSitemapLease.Id}");
    _ = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true);
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [AvailableAt]=DATEADD(second,-1,SYSDATETIMEOFFSET()) WHERE [Id]={firstSitemapLease.Id}");
    var resumedSitemapLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Sitemap recovery lease missing.");
    try { await Handler(db, new SitemapFixturePreview()).HandleAsync(resumedSitemapLease, default); throw new Exception("HTML fixture should interrupt."); } catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    if (await db.CrawlSitemaps.CountAsync(x => x.RunId == sitemapRun.Id && x.Completed) != 2 || !await db.CrawlPages.AnyAsync(x => x.RunId == sitemapRun.Id && x.Url == "https://example.com/from-sitemap") || await db.CrawlPages.AnyAsync(x => x.RunId == sitemapRun.Id && x.Url.Contains("outside.example"))) throw new Exception("Sitemap recovery, nested index, or scope failed.");
    if (!await queue.CompleteAsync(resumedSitemapLease)) throw new Exception("Sitemap recovery completion failed.");
    var (changedRun, changedLease) = await NewSitemapRun(false);
    try { await Handler(db, new SitemapFixturePreview(interruptSecondBatch: true)).HandleAsync(changedLease, default); } catch (OperationCanceledException) { }
    await Handler(db, new SitemapFixturePreview(changed: true)).HandleAsync(changedLease, default);
    db.ChangeTracker.Clear();
    var changedState = await db.CrawlRuns.SingleAsync(x => x.Id == changedRun.Id);
    if (changedState.Status != "Stopped" || changedState.StopReason != "SITEMAP_CHANGED_OR_INVALID") throw new Exception("Changed sitemap did not stop safely.");
    if (!await queue.CompleteAsync(changedLease)) throw new Exception("Changed sitemap fixture completion failed.");
    foreach (var action in new[] { "pause", "cancel" })
    {
        var controlled = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, MaxPages = 1 };
        controlled.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, controlled.Id.ToString("N"), controlled.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(controlled); db.CrawlPages.Add(new CrawlPage { RunId = controlled.Id, Url = fullSource.BaseUrl, UrlHash = CrawlHandler.Hash(fullSource.BaseUrl) }); await db.SaveChangesAsync();
        var controlledLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Controlled lease missing.");
        var duringFetch = new FixturePreview(beforeReturn: async () => {
            await using var controlDb = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
            var response = await CrawlEndpoints.Control(fullSource.Id, controlled.Id, action, controlDb, default);
            if (response is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Control request failed.");
        });
        await Handler(db, duringFetch).HandleAsync(controlledLease, default);
        db.ChangeTracker.Clear();
        var controlState = await db.CrawlRuns.SingleAsync(x => x.Id == controlled.Id);
        if (controlState.Status != (action == "pause" ? "Paused" : "Cancelled") || await db.CrawlPages.AnyAsync(x => x.RunId == controlled.Id && x.Processed) || await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == controlled.Id) || await queue.CompleteAsync(controlledLease)) throw new Exception("Control did not fence the in-flight response.");
        if (await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) is not null) throw new Exception("Paused or cancelled job was claimed.");
        db.ChangeTracker.Clear();
        var resume = await CrawlEndpoints.Control(fullSource.Id, controlled.Id, "resume", db, default);
        if (action == "cancel")
        {
            if (resume is not IStatusCodeHttpResult { StatusCode: 409 } || await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) is not null) throw new Exception("Cancelled crawl resumed.");
        }
        else
        {
            if (resume is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Paused crawl did not resume.");
            var resumedControl = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Resumed lease missing.");
            if (resumedControl.Token == controlledLease.Token || await queue.CompleteAsync(controlledLease)) throw new Exception("Old lease remained valid after resume.");
            db.ChangeTracker.Clear();
            var cancel = await CrawlEndpoints.Control(fullSource.Id, controlled.Id, "cancel", db, default);
            if (cancel is not IStatusCodeHttpResult { StatusCode: 200 } || await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) is not null) throw new Exception("Resumed crawl did not cancel.");
        }
        db.ChangeTracker.Clear();
    }
    // Unknown crawler handler outcomes are resumable only when the pending
    // frontier exists and source and access revisions still match.
    {
        var recovered = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, Status = "Running", MaxPages = 0 };
        recovered.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, recovered.Id.ToString("N"), recovered.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(recovered); db.CrawlPages.Add(new CrawlPage { RunId = recovered.Id, Url = fullSource.BaseUrl, UrlHash = CrawlHandler.Hash(fullSource.BaseUrl) }); await db.SaveChangesAsync();
        var recoveryOldLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Recovery fixture lease missing.");
        if (!await queue.FailAsync(recoveryOldLease, JobFailure.UnknownOutcome, "HANDLER_EXCEPTION", 5)) throw new Exception("Recovery fixture fail failed.");
        db.ChangeTracker.Clear();
        var storedRecovery = await db.CrawlRuns.SingleAsync(x => x.Id == recovered.Id);
        storedRecovery.SourceRevision = fullSource.Revision + 1; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        if (await CrawlEndpoints.Control(fullSource.Id, recovered.Id, "resume", db, default) is not IStatusCodeHttpResult { StatusCode: 409 }) throw new Exception("Stale source revision was resumed.");
        db.ChangeTracker.Clear(); storedRecovery = await db.CrawlRuns.SingleAsync(x => x.Id == recovered.Id);
        storedRecovery.SourceRevision = fullSource.Revision; storedRecovery.AccessRevision = 42; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        if (await CrawlEndpoints.Control(fullSource.Id, recovered.Id, "resume", db, default) is not IStatusCodeHttpResult { StatusCode: 409 }) throw new Exception("Stale access revision was resumed.");
        db.ChangeTracker.Clear(); storedRecovery = await db.CrawlRuns.SingleAsync(x => x.Id == recovered.Id);
        storedRecovery.AccessRevision = 0; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var response = await CrawlEndpoints.Control(fullSource.Id, recovered.Id, "resume", db, default);
        if (response is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("NeedsReview crawl did not resume.");
        if (await queue.CompleteAsync(recoveryOldLease) || !await db.CrawlPages.AnyAsync(x => x.RunId == recovered.Id && !x.Processed)) throw new Exception("Resume lost pending frontier or allowed stale lease.");
        var newLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Resumed lease missing.");
        if (newLease.Id != recovered.JobId || newLease.Token == recoveryOldLease.Token) throw new Exception("Resume did not issue fresh lease.");
        db.ChangeTracker.Clear();
        if (await CrawlEndpoints.Control(fullSource.Id, recovered.Id, "cancel", db, default) is not IStatusCodeHttpResult { StatusCode: 200 }) throw new Exception("Recovery fixture cleanup failed.");
        db.ChangeTracker.Clear();
    }
    foreach (var code in new[] { 403, 429 })
    {
        var blockedRun = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, MaxPages = 0, MaxDepth = 0 };
        blockedRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, blockedRun.Id.ToString("N"), blockedRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(blockedRun); db.CrawlPages.Add(new CrawlPage { RunId = blockedRun.Id, Url = fullSource.BaseUrl, UrlHash = CrawlHandler.Hash(fullSource.BaseUrl) }); await db.SaveChangesAsync();
        var blockedLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Blocked crawl lease missing.");
        await Handler(db, new BlockedFixturePreview(code)).HandleAsync(blockedLease, default);
        db.ChangeTracker.Clear();
        var blocked = await db.CrawlRuns.SingleAsync(x => x.Id == blockedRun.Id);
        if (blocked.Status != "Stopped" || blocked.StopReason != $"HTTP_{code}" || blocked.ProcessedPages != 1 || blocked.FailedPages != 1 || await db.IndexedSourcePages.AnyAsync(x => x.LastRunId == blockedRun.Id)) throw new Exception("Blocked request counted incorrectly or indexed as successful.");
        if (!await queue.CompleteAsync(blockedLease)) throw new Exception("Blocked fixture completion failed.");
    }
    if (args.Length == 1)
    {
        var fixture = System.Text.Json.JsonSerializer.Deserialize<PreviewObservation>(File.ReadAllText(args[0]), new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true }) ?? throw new Exception("Fixture missing.");
        var fixtureSource = new DiscoverySource { Name = "Structured fixture", BaseUrl = "https://avval.ir/", Status = SourceReviewStatus.Approved };
        db.DiscoverySources.Add(fixtureSource);
        var fixtureRun = new CrawlRun { SourceId = fixtureSource.Id, SourceRevision = fixtureSource.Revision, MaxPages = 1, MaxDepth = 0 };
        fixtureRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, fixtureRun.Id.ToString("N"), fixtureRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
        db.CrawlRuns.Add(fixtureRun);
        db.CrawlPages.Add(new CrawlPage { RunId = fixtureRun.Id, Url = fixture.SourceUrl, UrlHash = CrawlHandler.Hash(fixture.SourceUrl) });
        await db.SaveChangesAsync();
        var fixtureLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Fixture lease missing.");
        if (fixtureLease.Id != fixtureRun.JobId) throw new Exception("Wrong fixture job claimed.");
        await Handler(db, new ObservationFixturePreview(fixture)).HandleAsync(fixtureLease, default);
        db.ChangeTracker.Clear();
        var saved = await db.Organizations.SingleAsync(x => x.SourceId == fixtureSource.Id);
        if (string.IsNullOrWhiteSpace(saved.Address) || await db.OrganizationPhones.CountAsync(x => x.OrganizationId == saved.Id) < 2) throw new Exception("Structured fixture was not saved with its address and phones.");
        if (saved.CategoryId is null || !await db.SourceCategories.AnyAsync(x => x.SourceId == fixtureSource.Id && x.CategoryId == saved.CategoryId)) throw new Exception("Structured fixture category was not assigned with source evidence.");
        if (!await queue.CompleteAsync(fixtureLease)) throw new Exception("Could not finish structured fixture.");
        Console.WriteLine("Extracted structured fixture saved to temporary SQL database with address, multiple phones and category evidence.");
    }
    var segment = new CustomerSegment {Name="Fixture group", UpdatedBy="fixture"};
    var reviewSource = new DiscoverySource {Name="Review source",BaseUrl="https://review.example/",Status=SourceReviewStatus.Approved};
    db.CustomerSegments.Add(segment);
    db.DiscoverySources.Add(reviewSource);
    var reviewRun = new CrawlRun { SourceId=reviewSource.Id, SourceRevision=1, MaxPages=1, MaxDepth=0 };
    reviewRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind,reviewRun.Id.ToString("N"),reviewRun.Id.ToString(),DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(reviewRun);
    db.CrawlPages.Add(new CrawlPage {RunId=reviewRun.Id,Url=reviewSource.BaseUrl,UrlHash=CrawlHandler.Hash(reviewSource.BaseUrl)});
    await db.SaveChangesAsync();
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT DiscoveryPlans VALUES ({reviewRun.Id},{segment.Id},1,'fixture')");
    var reviewLease = await queue.ClaimAsync(CrawlHandler.Kind,TimeSpan.FromSeconds(120),true) ?? throw new Exception("No review lease.");
    var detail = new PreviewObservation(reviewSource.BaseUrl,"Review",["02112345678","02187654321"],"School","unknown","unknown",
        IsBusinessDetail:true,BusinessName:"Review",ImageUrls:["https://review.example/image.png","javascript:invalid"],
        PhoneEvidence:[new("02112345678","tel")],CategoryEvidence:[new("School","breadcrumb")]);
    await Handler(db,new ObservationFixturePreview(detail)).HandleAsync(reviewLease,default);
    var payload = await db.Database.SqlQuery<string>($"SELECT Payload AS [Value] FROM DiscoveryCandidates WHERE RunId={reviewRun.Id} AND Decision IS NULL").SingleAsync();
    using var json = System.Text.Json.JsonDocument.Parse(payload);
    var evidence = json.RootElement.GetProperty("Evidence");
    if (evidence.GetProperty("Phones").GetArrayLength()!=2 || evidence.GetProperty("Images").GetArrayLength()!=1 ||
        evidence.GetProperty("PhoneEvidence")[0].GetProperty("Kind").GetString()!="tel" ||
        evidence.GetProperty("CategoryEvidence")[0].GetProperty("Kind").GetString()!="breadcrumb" ||
        await db.Organizations.AnyAsync(o=>o.SourceId==reviewSource.Id)) throw new Exception("Review gate or evidence failed.");
    if (!await queue.CompleteAsync(reviewLease)) throw new Exception("Review lease not completed.");
    Console.WriteLine("Crawl review gate, phone and image evidence checks passed.");
    var doctorSource = new DiscoverySource { Name = "Doctor fixture", BaseUrl = "https://doctors.example/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(doctorSource);
    var doctorRun = new CrawlRun { SourceId = doctorSource.Id, SourceRevision = doctorSource.Revision, MaxPages = 2, MaxDepth = 1 };
    doctorRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, doctorRun.Id.ToString("N"), doctorRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(doctorRun);
    foreach (var url in new[] { "https://doctors.example/doctor/1/visit-1", "https://doctors.example/doctor/1/" })
        db.CrawlPages.Add(new CrawlPage { RunId = doctorRun.Id, Url = url, UrlHash = CrawlHandler.Hash(url) });
    await db.SaveChangesAsync();
    var doctorLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Doctor lease missing.");
    await Handler(db, new DoctorFixturePreview()).HandleAsync(doctorLease, default);
    db.ChangeTracker.Clear();
    var doctors = await db.Organizations.Where(x => x.SourceId == doctorSource.Id).ToListAsync();
    if (doctors.Count != 1 || doctors[0].SourceUrl != "https://doctors.example/doctor/1/" || await db.OrganizationPhones.CountAsync(x => x.OrganizationId == doctors[0].Id) != 2) throw new Exception("Canonical doctor identity was not deduplicated or phone observations were lost.");
    if (doctors[0].CategoryId is null || !await db.SourceCategories.AnyAsync(x => x.SourceId == doctorSource.Id && x.CategoryId == doctors[0].CategoryId && x.Name == "ENT")) throw new Exception("Doctor specialty category was not imported and assigned.");
    if (!await queue.CompleteAsync(doctorLease)) throw new Exception("Doctor fixture completion failed.");
    var fullRun = new CrawlRun { SourceId = fullSource.Id, SourceRevision = fullSource.Revision, MaxPages = 0, MaxDepth = 0 };
    fullRun.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, fullRun.Id.ToString("N"), fullRun.Id.ToString("D"), DateTimeOffset.UtcNow.AddSeconds(-1));
    db.CrawlRuns.Add(fullRun); db.CrawlPages.Add(new CrawlPage { RunId = fullRun.Id, Url = fullSource.BaseUrl, UrlHash = CrawlHandler.Hash(fullSource.BaseUrl), Depth = 6 }); await db.SaveChangesAsync();
    var fullLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Full crawl lease missing.");
    try { await Handler(db, new BroadFixturePreview()).HandleAsync(fullLease, default); throw new Exception("Full crawl did not interrupt."); } catch (OperationCanceledException) { }
    db.ChangeTracker.Clear();
    if (await db.CrawlPages.CountAsync(x => x.RunId == fullRun.Id && x.Depth == 7 && !x.Processed) != 300) throw new Exception("Full crawl lost links or stopped at depth 5.");
    if (!await db.IndexedSourcePages.AnyAsync(x => x.SourceId == fullSource.Id && x.Url == fullSource.BaseUrl && x.Title == "Fixture" && x.LastRunId == fullRun.Id)) throw new Exception("Successful page was not indexed accurately.");
    Console.WriteLine("Crawl SQL checks passed: bounded traversal, category provenance, replay, lease expiry recovery, fencing and source suspension.");
}


finally
{
    SqlConnection.ClearAllPools();
    await using var master = new SqlConnection($"Server={sqlServer};Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync(); await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END";
    await command.ExecuteNonQueryAsync();
}

sealed class DoctorFixturePreview : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => Task.FromResult(new PreviewObservation(url, "Doctor", ["02112345678", "09121234567"], "ENT", "unknown", "requires_policy_check", BusinessName: "Doctor", Address: "Office", CategoryPaths: [[new("ENT", null)]], IsBusinessDetail: true, BusinessIdentityUrl: "https://doctors.example/doctor/1/"));
}

sealed class BroadFixturePreview : IDiscoveryPreview
{
    private int calls;
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => throw new Exception("Full crawl used bounded fetch.");
    public Task<PreviewObservation> FetchForCrawl(string url, string host, CancellationToken ct)
    {
        if (calls++ > 0) throw new OperationCanceledException();
        var links = Enumerable.Range(1, 300).Select(i => new PreviewLink("", $"https://example.com/page/{i}")).ToArray();
        return Task.FromResult(new PreviewObservation(url, "Fixture", [], null, "unknown", "requires_policy_check", links));
    }
}

sealed class ObservationFixturePreview(PreviewObservation observation) : IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct) =>
        new(await Fetch(url, new Uri(url).Host, ct), DateTimeOffset.UtcNow);
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => Task.FromResult(observation);
}

sealed class BlockedFixturePreview(int code) : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => throw new DiscoveryPreviewException($"HTTP {code}");
}

sealed class SitemapFixturePreview(int? code = null, bool interruptSecondBatch = false, bool changed = false, string? failure = null) : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => throw new OperationCanceledException();
    public Task<SitemapBatch> FetchSitemapBatch(string url, string host, int offset, string? expectedSha256, int batchSize, int maxDocumentBytes, CancellationToken ct)
    {
        if (failure is not null) throw new DiscoveryPreviewException(failure);
        if (code is int status) throw new DiscoveryPreviewException($"SITEMAP_HTTP_{status}");
        if (url.EndsWith("sitemap.xml"))
        {
            if (offset == 0) return Task.FromResult(new SitemapBatch("sitemapindex", ["https://example.com/child.xml"], new string('a', 64), 1));
            if (interruptSecondBatch) throw new OperationCanceledException();
            if (expectedSha256 != new string('a', 64)) throw new Exception("Sitemap hash was not resumed.");
            return Task.FromResult(new SitemapBatch("sitemapindex", ["https://outside.example/child.xml"], new string(changed ? 'c' : 'a', 64), null));
        }
        return Task.FromResult(new SitemapBatch("urlset", ["https://example.com/from-sitemap", "https://outside.example/no"], new string('b', 64), null));
    }
}


sealed class IranFixturePreview : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct)
    {
        if (url.EndsWith("/", StringComparison.Ordinal))
        {
            var links = Enumerable.Range(1, 25).Select(i => new PreviewLink("menu", $"https://iran-tejarat.com/Menu{i}/Menu{i}.html"))
                .Concat([new PreviewLink("advert", "https://iran-tejarat.com/Ads1813/2650029.html")]).ToArray();
            return Task.FromResult(new PreviewObservation(url, "Directory", [], null, "unknown", "requires_policy_check", links));
        }
        return Task.FromResult(new PreviewObservation(url, "Advert", [], null, "unknown", "requires_policy_check", [], BusinessName: "Advertiser", IsBusinessDetail: true));
    }
}

sealed class AsnafCategoryFixturePreview : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct)
    {
        if (url.Contains("/job/list/", StringComparison.Ordinal))
        {
            var entries = url.EndsWith("/1", StringComparison.Ordinal) ? new[] { new PreviewCategoryListingLink("https://asnafyab.ir/111"), new PreviewCategoryListingLink("https://asnafyab.ir/222") } : new[] { new PreviewCategoryListingLink("https://asnafyab.ir/222") };
            return Task.FromResult(new PreviewObservation(url, "Listing", [], null, "unknown", "requires_policy_check", CategoryListingLinks: entries));
        }
        return Task.FromResult(new PreviewObservation(url, "Business", [], null, "unknown", "requires_policy_check", BusinessName: "Fixture", IsBusinessDetail: true));
    }
}

sealed class AsnafLaterConflictPreview : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => Task.FromResult(
        new PreviewObservation(url, "Listing", [], null, "unknown", "requires_policy_check", CategoryListingLinks:
            [new PreviewCategoryListingLink("https://asnafyab.ir/333"), new PreviewCategoryListingLink("https://asnafyab.ir/444")]));
}

sealed class FixturePreview(bool abortOnDetail = false, Func<Task>? beforeReturn = null) : IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct) =>
        new(await Fetch(url, new Uri(url).Host, ct), DateTimeOffset.UtcNow);
    public async Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct)
    {
        if (beforeReturn is not null) await beforeReturn();
        if (abortOnDetail && !url.EndsWith("/", StringComparison.Ordinal)) throw new OperationCanceledException();
        PreviewCategorySegment[][] categories = [[new("Fixture parent", null), new("Fixture child", null)]];
        return url.EndsWith("/", StringComparison.Ordinal)
            ? new PreviewObservation(url, "Directory", [], null, "unknown", "requires_policy_check", [new("Detail", "https://example.com/business/1")], CategoryPaths: categories)
            : new PreviewObservation(url, "Business", ["02112345678", "۰۹۱۲۳۴۵۶۷۸۹"], null, "unknown", "requires_policy_check", [], BusinessName: "Fixture business", Address: "Fixture address", Website: "https://fixture.example/", Latitude: 35.6, Longitude: 51.4, CategoryPaths: categories, IsBusinessDetail: true, City: "Fixture city", StructuredEntities: [new("organization", "https://example.com/business/1", [new("name", "Fixture business", null, "Fixture business", "json_ld", null)])]);
    }
}
