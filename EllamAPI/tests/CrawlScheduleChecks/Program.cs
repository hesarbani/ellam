using Domain;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using EllamAPI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

var sqlServer = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var name = "EllamScheduleTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={sqlServer};Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
try
{
    await using var db = new EllamDbContext(options);
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(source);
    db.CrawlSchedules.Add(new CrawlSchedule { SourceId = source.Id, ListingUrl = "https://divar.ir/s/iran", LastErrorCode = "TEST" });
    db.CrawlAdvertisementIndex.Add(new CrawlAdvertisementIndex { SourceId = source.Id, ExternalId = "sample", Url = "https://divar.ir/v/a/sample" });
    await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    var schedule = await db.CrawlSchedules.SingleAsync();
    if (schedule.Enabled || schedule.LastErrorCode != "TEST") throw new Exception("Schedule defaults or error persistence failed.");
    db.CrawlAdvertisementIndex.Add(new CrawlAdvertisementIndex { SourceId = source.Id, ExternalId = "sample", Url = "https://divar.ir/v/b/sample" });
    try { await db.SaveChangesAsync(); throw new Exception("Duplicate index accepted."); } catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 }) { }
    db.ChangeTracker.Clear(); schedule = await db.CrawlSchedules.SingleAsync(); schedule.ProcessingPerMinute = 2;
    try { await db.SaveChangesAsync(); throw new Exception("Unsafe rate accepted."); } catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 547 }) { }
    Console.WriteLine("Crawl schedule SQL migration, disabled default, unique ad index and processing rate checks passed.");
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddDbContext<EllamDbContext>(o => o.UseSqlServer($"Server={sqlServer};Database={name};Trusted_Connection=True;TrustServerCertificate=True"));
    builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
    builder.Services.AddSingleton(_ => new EllamAPI.BackgroundJobs.DivarContinuousSession(builder.Configuration, builder.Environment));
    builder.Services.AddAuthorization();
    await using var app = builder.Build();
    app.UseAuthentication(); app.UseAuthorization(); app.MapCrawlScheduleEndpoints();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    var path = $"/api/v1/sources/{source.Id}/crawl-schedule";
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    Check((await client.GetAsync(path)).StatusCode == HttpStatusCode.Unauthorized, "unauthorized access");
    client.DefaultRequestHeaders.Add("X-Test-Role", "Sales");
    Check((await client.GetAsync(path)).StatusCode == HttpStatusCode.Forbidden, "sales access");
    client.DefaultRequestHeaders.Remove("X-Test-Role"); client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
    Check((await client.GetAsync(path)).IsSuccessStatusCode, "read schedule");
    Check((await client.GetAsync(path + "/items?page=1&pageSize=1")).IsSuccessStatusCode, "read index");
    Check((await client.PutAsJsonAsync(path, new { enabled = false, listingUrl = "https://evil.example/s/iran", intervalSeconds = 60, processingPerMinute = 1, revision = 0 })).StatusCode == HttpStatusCode.BadRequest, "invalid host accepted");
    Check((await client.PutAsJsonAsync(path, new { enabled = true, listingUrl = "https://divar.ir/s/iran", intervalSeconds = 60, processingPerMinute = 1, revision = 0 })).StatusCode == HttpStatusCode.Conflict, "activation without browser access");
    Check((await client.PutAsJsonAsync(path, new { enabled = false, listingUrl = "https://divar.ir/s/iran", intervalSeconds = 60, processingPerMinute = 1, revision = 0 })).IsSuccessStatusCode, "save schedule");
    Check((await client.PutAsJsonAsync(path, new { enabled = false, listingUrl = "https://divar.ir/s/iran", intervalSeconds = 60, processingPerMinute = 1, revision = 0 })).StatusCode == HttpStatusCode.Conflict, "stale revision accepted");
    await app.StopAsync();
    Console.WriteLine("Crawl schedule HTTP authorization, URL validation, access and revision checks passed.");
}

finally
{
    await using var master = new SqlConnection($"Server={sqlServer};Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
    await command.ExecuteNonQueryAsync();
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
