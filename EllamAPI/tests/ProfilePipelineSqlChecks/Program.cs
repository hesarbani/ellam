using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using EllamAPI;
using Microsoft.AspNetCore.Http;

var docs = JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[0]))!;
var database = "EllamProfileCrawlTest_" + Guid.NewGuid().ToString("N");
var connection = $"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True";
try
{
    await using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://avval.ir/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(source);
    var profile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, IsActive = true, ApprovedAt = DateTimeOffset.UtcNow, ApprovedBy = "test", RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/profile"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonld","selector":"$.telephone[0]"},{"name":"address","method":"jsonld","selector":"$.address.streetAddress"}]}""" };
    profile.ScopeKey = WebsiteProfileScope.Key(profile.RulesJson);
    db.WebsiteProfileVersions.Add(profile);
    var unrelated = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, Version = 1, IsActive = true, ApprovedAt = DateTimeOffset.UtcNow, ApprovedBy = "test", RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/other"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"}]}""" };
    unrelated.ScopeKey = WebsiteProfileScope.Key(unrelated.RulesJson);
    db.WebsiteProfileVersions.Add(unrelated);
    var url = "https://avval.ir/profile/1bc8c/example";
    var run = new CrawlRun { SourceId = source.Id, SourceRevision = source.Revision, MaxPages = 1, MaxDepth = 1 };
    var queue = new SqlJobQueue(db);
    run.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, run.Id.ToString("N"), run.Id.ToString("D"), DateTimeOffset.UtcNow);
    db.CrawlRuns.Add(run); db.CrawlPages.Add(new CrawlPage { RunId = run.Id, Url = url, UrlHash = CrawlHandler.Hash(url) });
    await db.SaveChangesAsync();
    var lease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Lease missing");
    var result = await new CrawlHandler(db, new Fixture(docs)).HandleAsync(lease, default);
    if (result.Failure is not null) throw new Exception("Crawl failed: " + result.Failure);
    db.ChangeTracker.Clear();
    var organization = await db.Organizations.SingleAsync();
    var phoneCount = await db.OrganizationPhones.CountAsync(x => x.OrganizationId == organization.Id);
    if (phoneCount < 2 || string.IsNullOrWhiteSpace(organization.Address)) throw new Exception("Page did not populate business, both phones and address.");
    if (!await db.Set<ExtractedFieldObservation>().AnyAsync()) throw new Exception("No evidence was persisted.");
    var paused = new CrawlRun { SourceId = source.Id, SourceRevision = source.Revision, Status = "Paused", MaxPages = 1 };
    paused.JobId = await queue.EnqueueAsync(CrawlHandler.Kind, paused.Id.ToString("N"), paused.Id.ToString("D"), DateTimeOffset.UtcNow);
    db.CrawlRuns.Add(paused); await db.SaveChangesAsync();
    await db.QueuedJobs.Where(x => x.Id == paused.JobId).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, QueuedJobStatus.Paused));
    var known = new IndexedSourcePage { SourceId = source.Id, LastRunId = run.Id, Url = "https://avval.ir/profile/other", UrlHash = CrawlHandler.Hash("https://avval.ir/profile/other"), FirstObservedAt = DateTimeOffset.UtcNow, LastObservedAt = DateTimeOffset.UtcNow };
    var outside = new IndexedSourcePage { SourceId = source.Id, LastRunId = run.Id, Url = "https://avval.ir/profile-other/no", UrlHash = CrawlHandler.Hash("https://avval.ir/profile-other/no"), FirstObservedAt = DateTimeOffset.UtcNow, LastObservedAt = DateTimeOffset.UtcNow };
    db.IndexedSourcePages.AddRange(known, outside); await db.SaveChangesAsync();
    var request = new ReprocessProfileInput(Guid.NewGuid());
    var accepted = await WebsiteProfileEndpoints.Reprocess(source.Id, profile.Id, request, db, default);
    if ((accepted as IStatusCodeHttpResult)?.StatusCode != 202) throw new Exception("Reprocess request failed.");
    var replay = await WebsiteProfileEndpoints.Reprocess(source.Id, profile.Id, request, db, default);
    if ((replay as IStatusCodeHttpResult)?.StatusCode != 200) throw new Exception("Reprocess is not idempotent.");
    db.ChangeTracker.Clear();
    if ((await db.CrawlRuns.SingleAsync(x => x.Id == paused.Id)).Status != "Paused" || (await db.QueuedJobs.SingleAsync(x => x.Id == paused.JobId)).Status != QueuedJobStatus.Paused) throw new Exception("Paused crawl changed.");
    var again = await WebsiteProfileEndpoints.Reprocess(source.Id, profile.Id, request, db, default);
    if ((again as IStatusCodeHttpResult)?.StatusCode != 200 || await db.CrawlRuns.CountAsync(x => x.Id == request.RequestId) != 1) throw new Exception("Repeated request was not idempotent.");
    var targets = await db.CrawlPages.Where(x => x.RunId == request.RequestId).Select(x => x.Url).ToListAsync();
    if (!targets.Contains(known.Url) || targets.Contains(outside.Url)) throw new Exception("Reprocessing escaped its URL scope.");
    var newRun = await db.CrawlRuns.SingleAsync(x => x.Id == request.RequestId);
    if (newRun.MaxDepth != 0 || newRun.MaxPages != int.MaxValue) throw new Exception("Reprocess can expand frontier.");
    await queue.CompleteAsync(lease);
    var reprocessLease = await queue.ClaimAsync(CrawlHandler.Kind, TimeSpan.FromSeconds(120), true) ?? throw new Exception("Reprocess lease missing.");
    await db.WebsiteProfileVersions.Where(x => x.Id == profile.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsActive, false));
    var revokedRun = await new CrawlHandler(db, new Fixture(docs)).HandleAsync(reprocessLease, default);
    db.ChangeTracker.Clear();
    var stopped = await db.CrawlRuns.SingleAsync(x => x.Id == request.RequestId);
    if (revokedRun.Failure is not null || stopped.Status != "Stopped" || stopped.StopReason != "PROFILE_REVOKED" || stopped.ProcessedPages != 0) throw new Exception("Revoked profile did not stop reprocessing before fetching.");
    await db.WebsiteProfileVersions.Where(x => x.Id == profile.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsActive, true));
    var directory = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, Version = 3, IsActive = true, ApprovedAt = DateTimeOffset.UtcNow, ApprovedBy = "test", RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"Listing","urlPrefix":"/profile"}],"fields":[{"name":"detail_link","method":"css","selector":"a.card"}]}""" };
    directory.ScopeKey = WebsiteProfileScope.Key(directory.RulesJson);
    db.WebsiteProfileVersions.Add(directory);
    var listingUrl = "https://avval.ir/profile/listing";
    db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = source.Id, LastRunId = run.Id, Url = listingUrl, UrlHash = CrawlHandler.Hash(listingUrl), PageType = "Listing" });
    await db.SaveChangesAsync();
    var directoryRequest = new ReprocessProfileInput(Guid.NewGuid());
    if ((await WebsiteProfileEndpoints.Reprocess(source.Id, directory.Id, directoryRequest, db, default) as IStatusCodeHttpResult)?.StatusCode != 202) throw new Exception("Listing reprocessing request failed.");
    var directoryTargets = await db.CrawlPages.Where(x => x.RunId == directoryRequest.RequestId).Select(x => x.Url).ToListAsync();
    if (directoryTargets.Count != 1 || directoryTargets[0] != listingUrl) throw new Exception("Reprocessing selected an unrelated or unknown page type.");
    Console.WriteLine("Explicit reprocessing passed: paused run unchanged, idempotent request, URL scope, no expansion and profile revocation.");
    Console.WriteLine($"SQL crawl passed: one business, {phoneCount} phones, address and evidence saved in temporary database.");
}
finally
{
    await using var master = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END";
    await command.ExecuteNonQueryAsync();
}

sealed class Fixture(string[] documents) : IDiscoveryPreview
{
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => throw new Exception("Approved profile was not sent to fetcher.");
    public Task<PreviewObservation> FetchForProfile(string url, string host, bool allLinks, string rules, CancellationToken ct) => Task.FromResult(new PreviewObservation(url, "Fixture", [], null, "unknown", "requires_policy_check", ProfileJsonDocuments: documents));
}
