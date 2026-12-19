using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

var name = "EllamAccessGuardTest_" + Guid.NewGuid().ToString("N");
var server = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={server};Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Guard fixture", BaseUrl = "https://example.test/", Status = SourceReviewStatus.Approved };
    var org = new Organization { Name = "Fixture", SourceId = source.Id, SourceUrl = "https://example.test/business/1" };
    db.DiscoverySources.Add(source); db.Organizations.Add(org);
    var access = new SourceAccessSetting { SourceId = source.Id, Mode = "BearerToken" };
    db.SourceAccessSettings.Add(access); await db.SaveChangesAsync();
    var preview = new GuardPreview();
    var settings = new AiSettingsStore(new ConfigurationBuilder().Build());
    foreach (var mode in new[] { "BearerToken", "BrowserSession" })
    {
        access.Mode = mode; await db.SaveChangesAsync();
        var refresh = await OrganizationRefreshEndpoint.Handle(org.Id, db, preview, default);
        var orgAi = await OrganizationAiPreviewEndpoint.Handle(org.Id, new(), db, preview, settings, default);
        var sourceAi = await SourcePageAiEndpoint.Handle(source.Id, new(org.SourceUrl), db, preview, settings, default);
        if (refresh is not IStatusCodeHttpResult { StatusCode: 409 } || orgAi is not IStatusCodeHttpResult { StatusCode: 409 } || sourceAi is not IStatusCodeHttpResult { StatusCode: 409 } || preview.Calls != 0)
            throw new Exception($"{mode} endpoint guard allowed a public fetch.");
        var policy = new BusinessAiAutomationSnapshot(source.Id, source.Revision, 1, "Ollama", "fixture", false);
        var aiJob = new BusinessAiJob(org.Id, org.SourceUrl, policy);
        var structureJob = new SiteStructureJob(org.SourceUrl, policy);
        JobLease Lease(string kind, object payload) => new(Guid.NewGuid(), Guid.NewGuid(), kind, "guard", JsonSerializer.Serialize(payload), 1, DateTimeOffset.UtcNow.AddMinutes(2));
        var ai = await new BusinessAiHandler(db, preview, settings).HandleAsync(Lease(BusinessAiHandler.Kind, aiJob), default);
        var structure = await new SiteStructureHandler(db, preview, settings).HandleAsync(Lease(SiteStructureHandler.Kind, structureJob), default);
        if (ai.Failure != JobFailure.Permanent || ai.ErrorCode != "SOURCE_ACCESS_NOT_READY" || structure.Failure != JobFailure.Permanent || structure.ErrorCode != "SOURCE_ACCESS_NOT_READY" || preview.Calls != 0)
            throw new Exception($"{mode} background guard allowed a public fetch.");
    }
    // An explicitly public source still goes through the normal refresh path.
    access.Mode = "Public"; await db.SaveChangesAsync();
    var publicRefresh = await OrganizationRefreshEndpoint.Handle(org.Id, db, preview, default);
    if (publicRefresh is not IStatusCodeHttpResult { StatusCode: 200 } || preview.Calls != 1)
        throw new Exception("Public source refresh was incorrectly blocked.");
    Console.WriteLine("Independent source access guard checks passed.");
}
finally { await db.Database.EnsureDeletedAsync(); }

sealed class GuardPreview : IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct) =>
        new(await Fetch(url, new Uri(url).Host, ct), DateTimeOffset.UtcNow);
    public int Calls { get; private set; }
    public Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(new PreviewObservation(url, "Fixture", [], null, "unknown", "requires_policy_check", BusinessName: "Fixture", IsBusinessDetail: true));
    }
}
