using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
Check(ContactCommands.Validate(new ContactInput(null, null, "09120000000", null, false)) is null, "Phone-only contact rejected");
Check(ContactCommands.Validate(new ContactInput(null, "", "", null, false)) is not null, "Empty contact accepted");
Check(ContactCommands.Validate(new ContactInput(Guid.Empty, "Named", null, null, false)) is not null, "Empty organization ID accepted");
var database = "EllamIndependentContactTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    await db.GetService<IMigrator>().MigrateAsync("20261203235900_AddSourceAdvertisements");
    var organization = new Organization { Name = "Existing business" };
    var existing = new Contact { Name = "Existing contact", OrganizationId = organization.Id };
    db.AddRange(organization, existing);
    await db.SaveChangesAsync();
    await db.Database.MigrateAsync();
    var person = new Contact { Name = "", OrganizationId = null, BusinessPhone = "09120000000" };
    db.Add(person);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    var loaded = await db.Contacts.SingleAsync(x => x.Id == person.Id);
    Check(loaded.OrganizationId is null && loaded.Name == "", "Independent contact changed");
    Check((await db.Contacts.SingleAsync(x => x.Id == existing.Id)).OrganizationId == organization.Id, "Existing contact relationship changed");
    var evaluator = new ContactConsentEvaluator(db);
    Check(await evaluator.Evaluate(person.Id, PermissionChannel.Sms, "marketing", default) == ConsentEvaluation.NoConsent, "Independent contact must not imply consent");
    Console.WriteLine("Independent contact checks passed.");
}
finally { await db.Database.EnsureDeletedAsync(); }
