using System.Text.Json;
using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

var database = "EllamDuplicatesTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://example.test/", Status = SourceReviewStatus.Approved };
    var target = new Organization { Name = "Target", BusinessPhone = "02111111111", SourceId = source.Id, SourceUrl = "https://example.test/target" };
    db.DiscoverySources.Add(source); db.Organizations.Add(target);
    for (var i = 0; i < 12; i++)
    {
        var item = new Organization { Name = $"Candidate {i:D2}", SourceId = source.Id, SourceUrl = $"https://example.test/candidate/{i}" };
        db.Organizations.Add(item);
        db.OrganizationPhones.Add(new OrganizationPhone { OrganizationId = item.Id, SourceId = source.Id, Number = "02111111111", SourceUrl = "https://example.test/" });
    }
    db.Organizations.Add(new Organization { Name = "Unrelated", BusinessPhone = "02199999999", SourceId = source.Id, SourceUrl = "https://example.test/unrelated" });
    await db.SaveChangesAsync();
    var response = await OrganizationDuplicateCandidatesEndpoint.List(target.Id, 2, 5, db, default);
    if (response is not IValueHttpResult value || value.Value is null) throw new Exception("Missing page response.");
    using var data = JsonDocument.Parse(JsonSerializer.Serialize(value.Value));
    var json = data.RootElement;
    if (json.GetProperty("total").GetInt32() != 12 || json.GetProperty("items").GetArrayLength() != 5 || json.GetProperty("page").GetInt32() != 2) throw new Exception("Candidate filtering or pagination failed.");
    if (json.GetProperty("items").EnumerateArray().Any(x => x.GetProperty("sharedPhones")[0].GetString() != "02111111111")) throw new Exception("Shared phone missing.");
    if ((await OrganizationDuplicateCandidatesEndpoint.List(Guid.NewGuid(), 1, 5, db, default) as IStatusCodeHttpResult)?.StatusCode != 404) throw new Exception("Unknown organization was not rejected.");
    if (await db.Organizations.CountAsync() != 14) throw new Exception("Candidates changed data.");
    Console.WriteLine("Organization duplicate candidate checks passed.");
}
finally { await db.Database.EnsureDeletedAsync(); }
