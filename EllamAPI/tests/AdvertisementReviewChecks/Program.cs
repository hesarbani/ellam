using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
var database = "EllamReviewTest_" + Guid.NewGuid().ToString("N");
var server = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var connection = $"Server={server};Database={database};Trusted_Connection=True;TrustServerCertificate=True";
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<EllamDbContext>(o => o.UseSqlServer(connection));
builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
builder.Services.AddAuthorization();
await using var app = builder.Build();
app.UseAuthentication(); app.UseAuthorization(); app.MapSourceAdvertisementEndpoints();
var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://divar.ir", Status = SourceReviewStatus.Approved };
var ad = new SourceAdvertisement { SourceId = source.Id, ExternalId = "a", Url = "https://divar.ir/v/a/a", Title = "Fixture" };
var review = new AdvertisementPartyReview { AdvertisementId = ad.Id };
var contact = new Contact { Name = "", BusinessPhone = "09120000000" };
try
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<EllamDbContext>();
        await db.Database.MigrateAsync(); db.AddRange(source, ad, review, contact); await db.SaveChangesAsync();
    }
    await app.StartAsync();
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient { BaseAddress = new Uri(address) };
    Check((await client.GetAsync("/api/v1/advertisement-party-reviews?status=Pending")).StatusCode == HttpStatusCode.Unauthorized, "unauthenticated denied");
    client.DefaultRequestHeaders.Add("X-Test-Role", "Sales");
    Check((await client.GetAsync("/api/v1/advertisement-party-reviews?status=Pending")).StatusCode == HttpStatusCode.Forbidden, "sales denied");
    const string pendingAds = "/api/v1/source-advertisements?pendingOnly=true";
    Check((await client.GetAsync(pendingAds)).StatusCode == HttpStatusCode.Forbidden, "sales review filter denied");
    Check(!(await client.GetStringAsync("/api/v1/source-advertisements")).Contains(review.Id.ToString()), "review id hidden");
    client.DefaultRequestHeaders.Remove("X-Test-Role"); client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
    Check((await client.GetStringAsync(pendingAds + "&search=Fixture&sourceId=" + source.Id)).Contains(review.Id.ToString()), "filtered review id");
    Check(!(await client.GetStringAsync(pendingAds + "&search=missing")).Contains(review.Id.ToString()), "review search");
    var list = await client.GetAsync("/api/v1/advertisement-party-reviews?status=Pending&page=1&pageSize=1");
    Check(list.IsSuccessStatusCode && (await list.Content.ReadAsStringAsync()).Contains(review.Id.ToString()), "pending list");
    Check((await client.PostAsJsonAsync($"/api/v1/advertisement-party-reviews/{review.Id}/resolve", new { action = "Person", partyId = contact.Id, confirmed = false })).StatusCode == HttpStatusCode.BadRequest, "confirmation required");
    var resolution = await client.PostAsJsonAsync($"/api/v1/advertisement-party-reviews/{review.Id}/resolve", new { action = "Person", partyId = contact.Id, confirmed = true });
    Check(resolution.IsSuccessStatusCode, "resolution failed: " + await resolution.Content.ReadAsStringAsync());
    Check((await client.PostAsJsonAsync($"/api/v1/advertisement-party-reviews/{review.Id}/resolve", new { action = "Person", partyId = contact.Id, confirmed = true })).StatusCode == HttpStatusCode.Conflict, "repeat should conflict");
    await using var verify = app.Services.CreateAsyncScope();
    Check(!(await client.GetStringAsync(pendingAds)).Contains(ad.Id.ToString()), "resolved advertisement removed");
    var checkedDb = verify.ServiceProvider.GetRequiredService<EllamDbContext>();
    Check(await checkedDb.AdvertisementPartyLinks.CountAsync(x => x.AdvertisementId == ad.Id && x.ContactId == contact.Id) == 1, "link missing");
    Check(await checkedDb.AdvertisementPartyReviews.AnyAsync(x => x.Id == review.Id && x.Status == "Resolved"), "status missing");
    Check(await checkedDb.AccountAuditEvents.AnyAsync(x => x.ActorId == "operator" && x.Action == "AdvertisementReviewResolved"), "audit missing");
    Check(!await checkedDb.ContactPermissions.AnyAsync(), "review implied consent");
    var linked = await checkedDb.AdvertisementPartyReviews.SingleAsync(x => x.Id == review.Id);
    linked.Status = "Pending"; linked.Reason = "CONFLICTING_EVIDENCE"; await checkedDb.SaveChangesAsync();
    Check((await client.PostAsJsonAsync($"/api/v1/advertisement-party-reviews/{review.Id}/resolve", new { action = "Person", partyId = contact.Id, confirmed = true })).StatusCode == HttpStatusCode.Conflict, "existing link must not be overwritten");
    var dismissed = await client.PostAsJsonAsync($"/api/v1/advertisement-party-reviews/{review.Id}/resolve", new { action = "Dismiss", partyId = (Guid?)null, confirmed = true });
    Check(dismissed.IsSuccessStatusCode, "existing-link conflict cannot be dismissed");
    Check(await checkedDb.AdvertisementPartyLinks.CountAsync(x => x.AdvertisementId == ad.Id && x.ContactId == contact.Id) == 1, "dismissal changed existing link");
    Console.WriteLine("Advertisement review checks passed.");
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
