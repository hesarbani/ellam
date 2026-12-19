using System.Net;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// SQL Server and the application can observe different clock ticks immediately after enqueue.
static async Task<JobLease?> ClaimReady(SqlJobQueue queue, string kind, TimeSpan duration, bool safe)
{
    for (var attempt = 0; attempt < 20; attempt++)
    {
        if (await queue.ClaimAsync(kind, duration, safe) is { } lease) return lease;
        await Task.Delay(25);
    }
    return null;
}
var server = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var database = "EllamStructureTest_" + Guid.NewGuid().ToString("N");
var connection = $"Server={server};Database={database};Trusted_Connection=True;TrustServerCertificate=True";
var secretDirectory = Path.Combine(Path.GetTempPath(), "ellam-structure-test-" + Guid.NewGuid().ToString("N"));
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiSettings:Directory"] = secretDirectory }).Build();
var settings = new AiSettingsStore(config);
if (!WebsiteProfileEndpoints.CanApproveAiProposal("Listing", "VALIDATED") ||
    !WebsiteProfileEndpoints.CanApproveAiProposal("Category", "VALIDATED") ||
    WebsiteProfileEndpoints.CanApproveAiProposal("Unknown", "VALIDATED") ||
    WebsiteProfileEndpoints.CanApproveAiProposal("BusinessDetail", "FIELD_MISMATCH"))
    throw new Exception("AI proposal activation safety gate failed.");
await settings.SaveAsync(new("Ollama", "mock", null, "127.0.0.1", 11434), default);
try
{
    await using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://example.test/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(source); db.Set<SiteStructurePolicy>().Add(new SiteStructurePolicy { SourceId = source.Id, Enabled = true, Provider = "Ollama", Model = "mock", UpdatedBy = "test" }); await db.SaveChangesAsync();
    var crawlRun = new CrawlRun { SourceId = source.Id }; db.CrawlRuns.Add(crawlRun); await db.SaveChangesAsync();
    var run = crawlRun.Id;
    for (var i = 0; i < 15; i++) {
        var url = $"https://example.test/profile/{i}";
        db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = source.Id, LastRunId = run, Url = url, UrlHash = CrawlHandler.Hash(url), HttpStatus = 200, PageType = "BusinessDetail", LastObservedAt = DateTimeOffset.UtcNow });
    }
    await db.SaveChangesAsync();
    async Task<Guid?> Enqueue(string url) { await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable); var result = await SiteStructureEnqueue.TryEnqueueAsync(db, run, source, url, default); await tx.CommitAsync(); return result; }
    const string firstUrl = "https://example.test/profile/0";
    var first = await Enqueue(firstUrl);
    if (first is null || await Enqueue(firstUrl) != first) throw new Exception("Enqueue idempotency failed.");
    for (var i = 1; i < 15; i++) if (await Enqueue($"https://example.test/profile/{i}") != first) throw new Exception("Pages must share one analysis batch.");
    if (await db.QueuedJobs.CountAsync(x => x.Kind == SiteStructureHandler.Kind) != 1) throw new Exception("Duplicate analysis batches.");
    if (await Enqueue("https://other.test/x") is not null) throw new Exception("Cross-origin enqueue accepted.");
    var queue = new SqlJobQueue(db); var lease = await ClaimReady(queue, SiteStructureHandler.Kind, TimeSpan.FromMinutes(4), true) ?? throw new Exception("Claim missing.");
    var preview = new FixturePreview(); var fake = new FakeHandler();
    var handler = new SiteStructureHandler(db, preview, settings, new WebsiteStructureAiAnalyzer(fake));
    if ((await handler.HandleAsync(lease, default)).Failure is not null) throw new Exception("Analysis failed.");
    if (await db.Set<SiteStructureProposal>().CountAsync() != 1 || await db.Set<WebsiteProfileVersion>().CountAsync(x => !x.IsActive && x.ApprovedAt == null) != 1) throw new Exception("Inactive draft was not saved.");
    var providerCalls = fake.Calls;
    if ((await handler.HandleAsync(lease, default)).Failure is not null || await db.Set<SiteStructureProposal>().CountAsync() != 1 || fake.Calls != providerCalls) throw new Exception("Duplicate replay called provider or stored another proposal.");
    await queue.CompleteAsync(lease);
    async Task<SiteStructureRetryResult> Retry(Guid sourceId, Guid jobId) { await using var other = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options); return await SiteStructureRetry.TryAsync(other, settings, sourceId, jobId, default); }
    if (await Retry(source.Id, lease.Id) != SiteStructureRetryResult.ProposalExists) throw new Exception("Existing proposal was allowed to retry.");
    async Task NextRevision() { db.ChangeTracker.Clear(); var policy = await db.Set<SiteStructurePolicy>().SingleAsync(); policy.Revision++; await db.SaveChangesAsync(); if (await Enqueue(firstUrl) is null) throw new Exception("New revision was not enqueued."); }
    await NextRevision();
    var empty = await ClaimReady(queue, SiteStructureHandler.Kind, TimeSpan.FromMinutes(4), true) ?? throw new Exception("Second claim missing.");
    preview.Sample = "";
    var noSample = await handler.HandleAsync(empty, default);
    if (noSample.ErrorCode != "NO_STRUCTURE_SAMPLE") throw new Exception("Missing sample not reported.");
    if (!await queue.FailAsync(empty, JobFailure.Permanent, "NO_STRUCTURE_SAMPLE", 5)) throw new Exception("Could not fail fixture job.");
    if (await Retry(Guid.NewGuid(), empty.Id) != SiteStructureRetryResult.NotFound) throw new Exception("Cross-source retry accepted.");
    await db.DiscoverySources.Where(x => x.Id == source.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.Revision, source.Revision + 1));
    if (await Retry(source.Id, empty.Id) != SiteStructureRetryResult.PolicyChanged) throw new Exception("Changed source revision accepted.");
    await db.DiscoverySources.Where(x => x.Id == source.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.Revision, source.Revision));
    await settings.SaveAsync(new("Ollama", "different-model", null, "127.0.0.1", 11434), default);
    if (await Retry(source.Id, empty.Id) != SiteStructureRetryResult.PolicyChanged) throw new Exception("Changed AI model accepted.");
    await settings.SaveAsync(new("Ollama", "mock", null, "127.0.0.1", 11434), default);
    var retries = await Task.WhenAll(Retry(source.Id, empty.Id), Retry(source.Id, empty.Id));
    if (retries.Count(x => x == SiteStructureRetryResult.Queued) != 1 || retries.Count(x => x == SiteStructureRetryResult.AlreadyPending) != 1) throw new Exception("Concurrent retry did not coalesce.");
    var retried = await ClaimReady(queue, SiteStructureHandler.Kind, TimeSpan.FromMinutes(4), true) ?? throw new Exception("Retried job not claimable.");
    if (retried.Id != empty.Id || retried.Attempts != 1 || await Retry(source.Id, empty.Id) != SiteStructureRetryResult.InvalidState) throw new Exception("Retry or active lease fencing failed.");
    await queue.CompleteAsync(retried);
    await NextRevision();
    var fenced = await ClaimReady(queue, SiteStructureHandler.Kind, TimeSpan.FromMinutes(4), true) ?? throw new Exception("Third claim missing.");
    preview.Sample = FixturePreview.ValidSample;
    await db.QueuedJobs.Where(x => x.Id == fenced.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.LeaseToken, Guid.NewGuid()));
    if ((await handler.HandleAsync(fenced, default)).Failure is not null || await db.Set<SiteStructureProposal>().CountAsync() != 1) throw new Exception("Lost lease stored output.");
    await NextRevision();
    var revoked = await ClaimReady(queue, SiteStructureHandler.Kind, TimeSpan.FromMinutes(4), true) ?? throw new Exception("Fourth claim missing.");
    await db.Set<SiteStructurePolicy>().Where(x => x.SourceId == source.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.Enabled, false).SetProperty(x => x.Revision, 2));
    var before = fake.Calls;
    if ((await handler.HandleAsync(revoked, default)).Failure is not null || fake.Calls != before) throw new Exception("Revoked policy called provider.");
    if (!await queue.FailAsync(revoked, JobFailure.Permanent, "TEST_REVOKED", 5) || await Retry(source.Id, revoked.Id) != SiteStructureRetryResult.PolicyChanged) throw new Exception("Retry accepted revoked policy.");
    var multi = new DiscoverySource { Name = "Multi type fixture", BaseUrl = "https://multi.example.test/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(multi);
    db.Set<SiteStructurePolicy>().Add(new SiteStructurePolicy { SourceId = multi.Id, Enabled = true, Provider = "Ollama", Model = "mock", UpdatedBy = "test" });
    var multiRun = new CrawlRun { SourceId = multi.Id }; db.CrawlRuns.Add(multiRun);
    foreach (var type in new[] { "BusinessDetail", "Listing", "Category" })
        for (var i = 0; i < 5; i++)
        {
            var pageUrl = $"https://multi.example.test/{type}/{i}";
            db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = multi.Id, LastRunId = multiRun.Id, Url = pageUrl, UrlHash = CrawlHandler.Hash(pageUrl), HttpStatus = 200, PageType = type, LastObservedAt = DateTimeOffset.UtcNow });
        }
    await db.SaveChangesAsync();
    await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
    {
        if (await SiteStructureEnqueue.TryEnqueueAsync(db, multiRun.Id, multi, "https://multi.example.test/Listing/0", default, force: true) is null) throw new Exception("Multi-type enqueue failed.");
        await tx.CommitAsync();
    }
    var jobs = await db.QueuedJobs.AsNoTracking().Where(x => x.Kind == SiteStructureHandler.Kind && x.IdempotencyKey.StartsWith($"structure:{multi.Id:N}:")).ToListAsync();
    var kinds = jobs.Select(x => JsonSerializer.Deserialize<SiteStructureJob>(x.Payload)?.PageType).ToHashSet();
    if (jobs.Count != 3 || !kinds.SetEquals(new[] { "BusinessDetail", "Listing", "Category" })) throw new Exception("Page types were not queued independently.");
    for (var group = 0; group < 21; group++)
        for (var i = 0; i < 5; i++)
        {
            var pageUrl = $"https://multi.example.test/group{group:D2}/{i}";
            db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = multi.Id, LastRunId = multiRun.Id, Url = pageUrl, UrlHash = CrawlHandler.Hash(pageUrl), HttpStatus = 200, PageType = "Listing", LastObservedAt = DateTimeOffset.UtcNow });
        }
    for (var i = 0; i < 5; i++)
    {
        var pageUrl = $"https://multi.example.test/BusinessDetail/list-{i}";
        db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = multi.Id, LastRunId = multiRun.Id, Url = pageUrl, UrlHash = CrawlHandler.Hash(pageUrl), HttpStatus = 200, PageType = "Listing", LastObservedAt = DateTimeOffset.UtcNow });
    }
    for (var i = 0; i < 5; i++)
    {
        var pageUrl = $"https://multi.example.test/unclassified/{i}";
        db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId = multi.Id, LastRunId = multiRun.Id, Url = pageUrl, UrlHash = CrawlHandler.Hash(pageUrl), HttpStatus = 200, PageType = null, LastObservedAt = DateTimeOffset.UtcNow });
    }
    await db.SaveChangesAsync();
    for (var batch = 0; batch < 2; batch++)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        await SiteStructureEnqueue.TryEnqueueAsync(db, multiRun.Id, multi, "https://multi.example.test/Listing/0", default, force: true);
        await tx.CommitAsync();
    }
    var allJobs = await db.QueuedJobs.AsNoTracking().Where(x => x.Kind == SiteStructureHandler.Kind && x.IdempotencyKey.StartsWith($"structure:{multi.Id:N}:")).ToListAsync();
    if (allJobs.Count != 26 || !allJobs.Any(x => JsonSerializer.Deserialize<SiteStructureJob>(x.Payload)?.PageType == "Unknown"))
        throw new Exception("Later page groups starved after the first enqueue batch.");
    Console.WriteLine("Site structure SQL integration checks passed.");
}
finally {
    // The test owns a randomly named database, including when an assertion fails.
    await using var cleanup = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
    await cleanup.Database.EnsureDeletedAsync();
    await settings.DeleteAsync(default);
    if (Directory.Exists(secretDirectory)) Directory.Delete(secretDirectory);
}

sealed class FixturePreview : IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct) =>
        new(await Fetch(url, new Uri(url).Host, ct), DateTimeOffset.UtcNow);
    public Task<StructurePreviewObservation> Structure(Guid sourceId, string url, CancellationToken ct) =>
        FetchForStructure(url, new Uri(url).Host, ct);
    public Task<PreviewObservation> Profile(Guid sourceId, string url, bool allLinks, string rules, CancellationToken ct) =>
        ((IDiscoveryPreview)this).FetchForProfile(url, new Uri(url).Host, allLinks, rules, ct);
    public const string ValidSample = "{\"name\":\"[redacted]\"}";
    public string Sample = ValidSample;
    public Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct) => Task.FromResult(new PreviewObservation(url, "", [], null, "unknown", "unknown"));
    public async Task<StructurePreviewObservation> FetchForStructure(string url, string allowedHost, CancellationToken ct) => new(await Fetch(url, allowedHost, ct), "", Sample);
}
sealed class FakeHandler : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        var inner = JsonSerializer.Serialize(new { fields = new[] { new { name = "name", method = "jsonld", selector = "$.name", evidence = "\"name\":\"[redacted]\"" } } });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { done = true, message = new { content = inner } })) });
    }
}
