using System.Text.Json;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

var database = "EllamOrgFilter_" + Guid.NewGuid().ToString("N");
try
{
    await using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options);
    await db.GetService<IMigrator>().MigrateAsync("20261202114303_AddOrganizationCategoryProvenance");
    await db.Database.ExecuteSqlRawAsync("INSERT INTO DiscoverySources (Id,Name,BaseUrl,Notes,Status,Revision,CreatedAt) VALUES (NEWID(),N'old one',N'https://legacy.invalid/',N'',0,1,SYSDATETIMEOFFSET()), (NEWID(),N'old two',N'https://LEGACY.invalid:443/path',N'',0,1,SYSDATETIMEOFFSET())");
    await db.Database.MigrateAsync();
    var legacy = await db.DiscoverySources.AsNoTracking().Where(x => x.Name.StartsWith("old ")).ToListAsync();
    if (legacy.Count != 2 || legacy.Count(x => x.SourceHostKey == "legacy.invalid") != 1 || legacy.Count(x => x.SourceHostKey == null) != 1) throw new Exception("Legacy migration did not preserve duplicate rows");
    var root = new BusinessCategory { Name = "root" };
    var child = new BusinessCategory { Name = "child", ParentId = root.Id };
    var other = new BusinessCategory { Name = "other" };
    var source = new DiscoverySource { Name = "source", BaseUrl = "https://example.com" };
    var source2 = new DiscoverySource { Name = "source2", BaseUrl = "https://other.example" };
    db.AddRange(root, child, other, source, source2);
    await db.SaveChangesAsync();
    var day = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero);
    db.Organizations.AddRange(
        new Organization { Name = "match", CategoryId = child.Id, SourceId = source.Id, City = "تهران", Province = "تهران", CreatedAt = day },
        new Organization { Name = "other category", CategoryId = other.Id, SourceId = source.Id, City = "تهران", Province = "تهران", CreatedAt = day },
        new Organization { Name = "other source", CategoryId = child.Id, SourceId = source2.Id, City = "تهران", Province = "تهران", CreatedAt = day },
        new Organization { Name = "other city", CategoryId = child.Id, SourceId = source.Id, City = "ری", Province = "تهران", CreatedAt = day },
        new Organization { Name = "other province", CategoryId = child.Id, SourceId = source.Id, City = "تهران", Province = "البرز", CreatedAt = day },
        new Organization { Name = "other date", CategoryId = child.Id, SourceId = source.Id, City = "تهران", Province = "تهران", CreatedAt = day.AddDays(1) });
    foreach (var entry in db.ChangeTracker.Entries<Organization>()) entry.Entity.SourceUrl = "https://example.com/" + entry.Entity.Id.ToString("N");
    await db.SaveChangesAsync();
    var result = await new PagedLists(db).Organizations(1, 20, "", root.Id, source.Id, "تهران", "تهران", day, day.AddDays(1), default);
    using var json = JsonDocument.Parse(JsonSerializer.Serialize(result));
    if (json.RootElement.GetProperty("Total").GetInt32() != 1 || json.RootElement.GetProperty("Items")[0].GetProperty("Name").GetString() != "match") throw new Exception("Combined or descendant filter failed.");
    var page = await new PagedLists(db).Organizations(2, 1, "", root.Id, source.Id, null, null, null, null, default);
    using var pageJson = JsonDocument.Parse(JsonSerializer.Serialize(page));
    if (pageJson.RootElement.GetProperty("Total").GetInt32() != 4 || pageJson.RootElement.GetProperty("Items").GetArrayLength() != 1) throw new Exception("Filtered pagination failed.");
    var commands = new DiscoverySourceCommands(new DiscoverySourceRepository(db));
    var created = await commands.Create(new("new", "https://EXAMPLE-TEST.invalid/first", ""), default);
    try { await commands.Create(new("duplicate", "https://example-test.invalid:443/other#part", ""), default); throw new Exception("Duplicate host was accepted"); } catch (DuplicateDiscoverySourceException) { }
    var otherSource = await commands.Create(new("other", "https://other-test.invalid", ""), default);
    try { await commands.Update(otherSource.Id, new("other", "https://example-test.invalid/", "", otherSource.Revision), default); throw new Exception("Duplicate update was accepted"); } catch (DuplicateDiscoverySourceException) { }
    await commands.Update(created.Id, new("same", "https://example-test.invalid/another", "", created.Revision), default);
    var conn = db.Database.GetConnectionString()!;
    async Task<bool> Compete() { await using var context = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(conn).Options); try { await new DiscoverySourceCommands(new DiscoverySourceRepository(context)).Create(new("race", "https://race-test.invalid", ""), default); return true; } catch (DuplicateDiscoverySourceException) { return false; } }
    var results = await Task.WhenAll(Compete(), Compete());
    if (results.Count(x => x) != 1) throw new Exception("Concurrent duplicate registration was not prevented");
    Console.WriteLine("Organization filters and source uniqueness checks passed.");
}
finally
{
    SqlConnection.ClearAllPools();
    await using var master = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END";
    await command.ExecuteNonQueryAsync();
}
