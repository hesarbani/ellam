using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

var database = "EllamConsentTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
try
{
    await db.Database.EnsureCreatedAsync();
    var organization = new Organization { Name = "Test" };
    var contact = new Contact { OrganizationId = organization.Id, Name = "Test" };
    db.AddRange(organization, contact);
    await db.SaveChangesAsync();
    var evaluator = new ContactConsentEvaluator(db);
    Task<ConsentEvaluation> Evaluate(PermissionChannel channel = PermissionChannel.Sms, string purpose = "marketing") => evaluator.Evaluate(contact.Id, channel, purpose, default);
    Check(await evaluator.Evaluate(Guid.Empty, PermissionChannel.Sms, "marketing", default) == ConsentEvaluation.InvalidRequest, "Empty ID accepted");
    Check(await evaluator.Evaluate(Guid.NewGuid(), PermissionChannel.Sms, "marketing", default) == ConsentEvaluation.ContactMissing, "Missing contact allowed");
    Check(await Evaluate() == ConsentEvaluation.NoConsent, "Missing history allowed");
    var now = DateTimeOffset.UtcNow;
    db.ContactPermissions.AddRange(Enumerable.Range(0, 1500).Select(i => new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "marketing", Decision = PermissionDecision.Revoked, Evidence = "test", ActorId = "test", RecordedAt = now.AddDays(-2).AddSeconds(i) }));
    db.ContactPermissions.Add(new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "marketing ", Decision = PermissionDecision.Granted, Evidence = "test", ActorId = "test", RecordedAt = now.AddSeconds(20) });
    db.ContactPermissions.Add(new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "Marketing", Decision = PermissionDecision.Granted, Evidence = "test", ActorId = "test", RecordedAt = now.AddSeconds(21) });
    await db.SaveChangesAsync();
    Check(await Evaluate() == ConsentEvaluation.Revoked, "Case or stored trailing space broadened consent");
    db.ContactPermissions.Add(new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "marketing", Decision = PermissionDecision.Granted, Evidence = "test", ActorId = "test", RecordedAt = now });
    await db.SaveChangesAsync();
    Check(await Evaluate() == ConsentEvaluation.Allowed, "Grant denied");
    Check(await Evaluate(PermissionChannel.Email) == ConsentEvaluation.NoConsent, "Other channel allowed");
    Check(await Evaluate(purpose: "MaRketing") == ConsentEvaluation.NoConsent, "Case mismatch allowed");
    Check(await Evaluate(purpose: "marketing ") == ConsentEvaluation.InvalidRequest, "Trailing space allowed");
    db.ContactPermissions.Add(new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "marketing", Decision = PermissionDecision.Revoked, Evidence = "test", ActorId = "test", RecordedAt = now.AddSeconds(1) });
    await db.SaveChangesAsync();
    Check(await Evaluate() == ConsentEvaluation.Revoked, "Revocation ignored");
    db.ContactPermissions.Add(new ContactPermission { ContactId = contact.Id, Channel = PermissionChannel.Sms, Purpose = "marketing", Decision = PermissionDecision.Granted, Evidence = "test", ActorId = "test", RecordedAt = now.AddSeconds(1) });
    await db.SaveChangesAsync();
    Check(await Evaluate() == ConsentEvaluation.Ambiguous, "Tied events allowed");
    contact.DoNotContact = true;
    await db.SaveChangesAsync();
    Check(await Evaluate() == ConsentEvaluation.Suppressed, "Suppression ignored");
    Console.WriteLine("Consent checks passed.");
}
finally
{
    await db.Database.EnsureDeletedAsync();
}
