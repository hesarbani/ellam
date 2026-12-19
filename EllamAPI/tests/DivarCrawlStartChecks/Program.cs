using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
var database = "EllamDivarStart_" + Guid.NewGuid().ToString("N");
var server = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var connection = $"Server={server};Database={database};Trusted_Connection=True;TrustServerCertificate=True";
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration["Crawl:EnableExperimentalDivarListing"] = "true";
builder.Services.AddDbContext<EllamDbContext>(o => o.UseSqlServer(connection));
builder.Services.AddScoped<IJobQueue, SqlJobQueue>();
builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
builder.Services.AddAuthorization();
await using var app = builder.Build();
app.UseAuthentication(); app.UseAuthorization(); app.MapCrawlEndpoints();
var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved, Revision = 1 };
var genericSource = new DiscoverySource { Name = "Generic fixture", BaseUrl = "https://example.com/directory/", Status = SourceReviewStatus.Approved, Revision = 1 };
try
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<EllamDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.DiscoverySources.AddRange(source, genericSource);
        db.SourceAccessSettings.Add(new SourceAccessSetting { SourceId = source.Id, Revision = 1, Mode = "BrowserSession" });
        await db.SaveChangesAsync();
    }
    await app.StartAsync();
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient { BaseAddress = new Uri(address) };
    var path = $"/api/v1/sources/{source.Id}/crawl";
    static object Input(string startUrl, bool fullCrawl = false) => new { maxPages = 5, maxDepth = 1, fullCrawl, startUrl };
    Check((await client.PostAsJsonAsync(path, Input("https://divar.ir/s/tehran"))).StatusCode == HttpStatusCode.Unauthorized, "unauthenticated denied");
    client.DefaultRequestHeaders.Add("X-Test-Role", "Sales");
    Check((await client.PostAsJsonAsync(path, Input("https://divar.ir/s/tehran"))).StatusCode == HttpStatusCode.Forbidden, "sales denied");
    client.DefaultRequestHeaders.Remove("X-Test-Role"); client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
    Check((await client.PostAsJsonAsync(path, Input("https://evil.example/s/tehran"))).StatusCode == HttpStatusCode.BadRequest, "external seed accepted");
    Check((await client.PostAsJsonAsync(path, Input("https://divar.ir/s/tehran", true))).StatusCode == HttpStatusCode.BadRequest, "full crawl accepted");
    Check((await client.PostAsJsonAsync(path, Input("https://divar.ir/v/a/id"))).StatusCode == HttpStatusCode.BadRequest, "ad seed accepted");
    var accepted = await client.PostAsJsonAsync(path, Input("https://divar.ir/s/tehran"));
    Check(accepted.StatusCode == HttpStatusCode.Accepted, "valid seed rejected: " + await accepted.Content.ReadAsStringAsync());
    using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
    var runId = json.RootElement.GetProperty("id").GetGuid();
    Check((await client.PostAsJsonAsync(path, Input("https://divar.ir/s/tehran"))).StatusCode == HttpStatusCode.Conflict, "duplicate active crawl accepted");
    await using var verify = app.Services.CreateAsyncScope();
    var checkedDb = verify.ServiceProvider.GetRequiredService<EllamDbContext>();
    var run = await checkedDb.CrawlRuns.AsNoTracking().SingleAsync(x => x.Id == runId);
    var page = await checkedDb.CrawlPages.AsNoTracking().SingleAsync(x => x.RunId == runId);
    var job = await checkedDb.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == run.JobId);
    Check(run.Status == "Pending" && run.MaxPages == 5 && run.MaxDepth == 1, "run persisted incorrectly");
    Check(page.Url == "https://divar.ir/s/tehran" && !page.Processed && page.Depth == 0, "seed persisted incorrectly");
    Check(job.Status == QueuedJobStatus.Pending && job.Kind == CrawlHandler.Kind && job.Payload == runId.ToString("D"), "queue job persisted incorrectly");

    var genericPath = $"/api/v1/sources/{genericSource.Id}/crawl";
    Check((await client.PostAsJsonAsync(genericPath, Input("https://evil.example/directory/category"))).StatusCode == HttpStatusCode.BadRequest, "foreign-host seed accepted");
    Check((await client.PostAsJsonAsync(genericPath, Input("https://example.com/outside/category"))).StatusCode == HttpStatusCode.BadRequest, "out-of-scope path seed accepted");
    var genericAccepted = await client.PostAsJsonAsync(genericPath, Input("https://example.com/directory/category"));
    Check(genericAccepted.StatusCode == HttpStatusCode.Accepted, "same-host, in-scope seed rejected: " + await genericAccepted.Content.ReadAsStringAsync());
    using var genericJson = JsonDocument.Parse(await genericAccepted.Content.ReadAsStringAsync());
    var genericRunId = genericJson.RootElement.GetProperty("id").GetGuid();
    await using var genericVerify = app.Services.CreateAsyncScope();
    var genericDb = genericVerify.ServiceProvider.GetRequiredService<EllamDbContext>();
    var genericPage = await genericDb.CrawlPages.AsNoTracking().SingleAsync(x => x.RunId == genericRunId);
    Check(genericPage.Url == "https://example.com/directory/category" && genericPage.Depth == 0, "generic custom seed was not persisted as the crawl root");
    var statusPath = genericPath + "-runs?page=1&pageSize=1&activeFirst=true";
    var testRun = await genericDb.CrawlRuns.SingleAsync(x => x.Id == genericRunId);
    var testJob = await genericDb.QueuedJobs.SingleAsync(x => x.Id == testRun.JobId);
    testJob.LastErrorCode = "SOURCE_FETCH_TIMEOUT";
    testJob.AvailableAt = DateTimeOffset.UtcNow.AddMinutes(5);
    genericDb.CrawlDomainThrottles.Add(new CrawlDomainThrottle { Host = DomainRequestThrottle.RetryKey("example.com"), NextAllowedAt = DateTimeOffset.UtcNow.AddMinutes(3) });
    await genericDb.SaveChangesAsync();
    using var pending = JsonDocument.Parse(await client.GetStringAsync(statusPath));
    var row = pending.RootElement.GetProperty("items")[0];
    Check(row.GetProperty("lastRetryReason").GetString() == "SOURCE_FETCH_TIMEOUT" &&
        row.GetProperty("nextAttemptAt").GetDateTimeOffset() > DateTimeOffset.UtcNow &&
        row.GetProperty("hostAvailableAt").GetDateTimeOffset() > DateTimeOffset.UtcNow, "Missing retry details");
    var controlPath = genericPath + "-runs/" + genericRunId + "/";
    Check((await client.PostAsync(controlPath + "pause", null)).IsSuccessStatusCode, "pause failed");
    using var paused = JsonDocument.Parse(await client.GetStringAsync(statusPath));
    Check(paused.RootElement.GetProperty("items")[0].GetProperty("canResume").GetBoolean(), "paused job cannot resume");
    Check((await client.PostAsync(controlPath + "resume", null)).IsSuccessStatusCode, "resume failed");
    genericDb.ChangeTracker.Clear();
    testJob = await genericDb.QueuedJobs.SingleAsync(x => x.Id == testRun.JobId);
    testJob.Status = QueuedJobStatus.DeadLetter;
    testJob.LastErrorCode = "SOURCE_FETCH_SECRET";
    await genericDb.SaveChangesAsync();
    var failed = await client.GetStringAsync(statusPath);
    Check(!failed.Contains("SECRET") && failed.Contains("CRAWL_ERROR") && JsonDocument.Parse(failed).RootElement.GetProperty("items")[0].GetProperty("resumeBlockReason").GetString() is not null, "unexpected failure details");
    Console.WriteLine("Divar crawl start HTTP and SQL checks passed.");
}
finally
{
    await app.StopAsync();
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<EllamDbContext>().Database.EnsureDeletedAsync();
}

public sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["X-Test-Role"].ToString();
        if (role == "") return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "operator"), new Claim(ClaimTypes.Role, role)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
