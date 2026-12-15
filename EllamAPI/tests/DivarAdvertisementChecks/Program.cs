using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

static void Check(bool value, string name) { if (!value) throw new Exception(name); }
var sourceId = Guid.NewGuid();
var data = new DivarAdvertisementObservation(sourceId, 1, 1, "https://divar.ir/v/sample/abc123", "Sample ad", null,
    "phone", ["۰۹۱۲۳۴۵۶۷۸۹", "+989123456789"], [new("املاک", "https://divar.ir/s/tehran/real-estate")]);
Check(DivarAdvertisementValidation.TryNormalize(data, out var id, out var numbers) && id == "abc123" && numbers.Length == 1, "normalization");
Check(!DivarAdvertisementValidation.TryNormalize(data with { Url = "https://evil.test/v/sample/abc123" }, out _, out _), "foreign URL");
Check(!DivarAdvertisementValidation.TryNormalize(data with { Phones = ["123"] }, out _, out _), "invalid number");
Check(!DivarAdvertisementValidation.TryNormalize(data with { CategoryPath = [new("x", "https://evil.test/s/x/y")] }, out _, out _), "foreign category");
var listing = "{\"status\":\"completed\",\"coverage\":\"visible_only\",\"may_be_truncated\":false,\"links\":{\"advertisements\":[\"https://divar.ir/v/a/id\"],\"listings\":[\"https://divar.ir/s/tehran/a\"]}}";
Check(DivarListingOutput.TryParse(listing, out var listingResult, out _) && listingResult!.Advertisements.Length == 1, "listing parsing");
Check(!DivarListingOutput.TryParse(listing.Replace("https://divar.ir/v/a/id", "https://evil.test/v/a/id"), out _, out _), "listing foreign URL");
Check(!DivarListingOutput.TryParse("{\"status\":\"failed\",\"error_code\":\"LISTING_RATE_LIMITED\"}", out _, out var reason) && reason == "LISTING_RATE_LIMITED", "listing rate failure");
Check(AdvertisementPartyEvidencePolicy.Classify(new("advertiser_type", "شخصی", null, null)) == AdvertisementPartyKind.Person, "person evidence");
Check(AdvertisementPartyEvidencePolicy.Classify(new("category", "شخصی", null, null)) == AdvertisementPartyKind.NeedsReview, "category is not evidence");
Check(AdvertisementPartyEvidencePolicy.Classify(new("advertiser_type", "تجاری", null, null)) == AdvertisementPartyKind.NeedsReview, "business requires name");
var proEvidence = new AdvertisementPartyEvidence("divar_pro_profile", "https://divar.ir/pro/NQLTODSU", "advertiser_name", "فروشگاه نمونه", "تهران، خیابان نمونه", 35.72, 51.42, "تهران", "تهران");
Check(AdvertisementPartyEvidencePolicy.Classify(proEvidence) == AdvertisementPartyKind.Business, "valid pro evidence");
Check(AdvertisementPartyEvidencePolicy.Classify(proEvidence with { Value = "https://divar.ir.evil.test/pro/NQLTODSU" }) == AdvertisementPartyKind.NeedsReview, "foreign pro rejected");
Check(AdvertisementPartyEvidencePolicy.Classify(proEvidence with { Value = "https://divar.ir/pro/NQLTODSU?x=1" }) == AdvertisementPartyKind.NeedsReview, "query pro rejected");
Check(AdvertisementPartyEvidencePolicy.Classify(proEvidence with { NameValue = null }) == AdvertisementPartyKind.NeedsReview, "pro requires observed name");
Console.WriteLine("Divar validation checks passed");

if (Environment.GetEnvironmentVariable("ELLAM_DIVAR_SQL_TEST") != "1") return;
var database = "EllamDivarCheck_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    if (Environment.GetEnvironmentVariable("ELLAM_DIVAR_MIGRATION_TEST") == "1") await db.Database.MigrateAsync();
    else await db.Database.EnsureCreatedAsync();
    db.DiscoverySources.Add(new DiscoverySource { Id = sourceId, Name = "test", BaseUrl = "https://divar.ir/", Status = SourceReviewStatus.Approved, Revision = 1 });
    db.SourceAccessSettings.Add(new SourceAccessSetting { SourceId = sourceId, Mode = "BrowserSession", Revision = 1 });
    await db.SaveChangesAsync();
    var store = new DivarAdvertisementStore(db);
    Check((await store.SaveAsync(data with { ContactState = "chat_only", Phones = [] }, default)).Disposition == DivarAdvertisementDisposition.ChatOnly, "chat only");
    Check((await store.SaveAsync(data with { ContactState = "unavailable", Phones = [] }, default)).Disposition == DivarAdvertisementDisposition.Unavailable, "unavailable");
    Check(!await db.SourceAdvertisements.AnyAsync(), "no writes for missing phone");
    Check((await store.SaveAsync(data, default)).Disposition == DivarAdvertisementDisposition.Saved, "save");
    db.ChangeTracker.Clear();
    Check((await store.SaveAsync(data with { Url = "https://divar.ir/v/another-slug/abc123", Title = "Updated" }, default)).Disposition == DivarAdvertisementDisposition.Saved, "idempotent save");
    db.ChangeTracker.Clear();
    var saved = await db.SourceAdvertisements.Include(x => x.Phones).SingleAsync();
    Check(saved.Title == "Updated" && saved.Phones.Count == 1 && saved.SourceCategoryId != null, "save contents");
    Check((await store.SaveAsync(data with { AccessRevision = 2 }, default)).Disposition == DivarAdvertisementDisposition.SourceChanged, "revision guard");
    db.ChangeTracker.Clear();
    await using (var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
    {
        Check((await store.SaveAsync(data with { Url = "https://divar.ir/v/another/def456" }, default)).Disposition == DivarAdvertisementDisposition.Saved, "outer transaction");
        await transaction.RollbackAsync();
    }
    db.ChangeTracker.Clear();
    Check(await db.SourceAdvertisements.CountAsync() == 1, "outer rollback restores checkpoint");
    var linker = new AdvertisementPartyLinker(db);
    var person = new AdvertisementPartyEvidence("advertiser_type", "شخصی", null, null);
    Check(await linker.LinkAsync(saved.Id, person, default) == AdvertisementPartyKind.Person, "link person");
    db.ChangeTracker.Clear();
    Check(await linker.LinkAsync(saved.Id, person, default) == AdvertisementPartyKind.Person, "idempotent link");
    Check(await db.Contacts.CountAsync() == 1 && await db.Set<AdvertisementPartyLink>().CountAsync() == 1, "unique link");
    var contact = await db.Contacts.SingleAsync();
    Check(contact.Name == "" && !contact.DoNotContact && !await db.ContactPermissions.AnyAsync(), "no fabricated name or permission");
    Check(await linker.LinkAsync(saved.Id, new("advertiser_type", "تجاری", "advertiser_name", "نام کسب‌وکار"), default) == AdvertisementPartyKind.NeedsReview, "conflicting evidence");
    db.ChangeTracker.Clear();
    var samePhone = await store.SaveAsync(data with { Url = "https://divar.ir/v/a/samephone" }, default);
    Check(await linker.LinkAsync(samePhone.AdvertisementId!.Value, person, default) == AdvertisementPartyKind.NeedsReview, "shared phone is ambiguous");
    db.ChangeTracker.Clear();
    Check(await linker.LinkAsync(samePhone.AdvertisementId!.Value, person, default) == AdvertisementPartyKind.NeedsReview, "shared phone retry");
    Check(await db.AdvertisementPartyReviews.CountAsync(x => x.AdvertisementId == samePhone.AdvertisementId && x.Reason == "SHARED_PHONE" && x.Status == "Pending") == 1, "review is durable and unique");
    db.ChangeTracker.Clear();
    var second = await store.SaveAsync(data with { Url = "https://divar.ir/v/a/business", Phones = ["02112345678"] }, default);
    Check(await linker.LinkAsync(second.AdvertisementId!.Value, null, default) == AdvertisementPartyKind.NeedsReview, "unknown evidence");
    Check(await db.AdvertisementPartyReviews.AnyAsync(x => x.AdvertisementId == second.AdvertisementId && x.Reason == "AMBIGUOUS_EVIDENCE" && x.Status == "Pending"), "unknown evidence queued");
    Check(await linker.LinkAsync(second.AdvertisementId!.Value, new("advertiser_type", "تجاری", "advertiser_name", "نام کسب‌وکار"), default) == AdvertisementPartyKind.Business, "business evidence");
    Check(await db.AdvertisementPartyReviews.AnyAsync(x => x.AdvertisementId == second.AdvertisementId && x.Status == "Resolved"), "resolved after link");
    Check(await db.Organizations.CountAsync() == 1 && await db.OrganizationPhones.CountAsync() == 1, "business provenance");
    db.ChangeTracker.Clear();
    var importer = new DivarPreviewImporter(db);
    var imported = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/import-person", Phones = ["09120000011"] }, person, default);
    Check(imported.Advertisement.Disposition == DivarAdvertisementDisposition.Saved && imported.Party == AdvertisementPartyKind.Person, "preview atomic person");
    Check(await db.Set<AdvertisementPartyLink>().AnyAsync(x => x.AdvertisementId == imported.Advertisement.AdvertisementId && x.ContactId != null), "preview person link");
    db.ChangeTracker.Clear();
    var review = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/import-unknown", Phones = ["09120000012"] }, null, default);
    Check(review.Advertisement.Disposition == DivarAdvertisementDisposition.Saved && review.Party == AdvertisementPartyKind.NeedsReview, "preview unknown review");
    Check(await db.AdvertisementPartyReviews.AnyAsync(x => x.AdvertisementId == review.Advertisement.AdvertisementId && x.Status == "Pending"), "preview review persisted");
    db.ChangeTracker.Clear();
    var chat = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/import-chat", ContactState = "chat_only", Phones = [] }, person, default);
    Check(chat.Advertisement.Disposition == DivarAdvertisementDisposition.ChatOnly && chat.Party == null && !await db.SourceAdvertisements.AnyAsync(x => x.ExternalId == "import-chat"), "preview chat is skipped");
    db.ChangeTracker.Clear();
    var pro = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/pro-one", Phones = ["09120000021"] }, proEvidence, default);
    Check(pro.Party == AdvertisementPartyKind.Business, "pro imported");
    db.ChangeTracker.Clear();
    var company = await db.Organizations.SingleAsync(x => x.SourceUrl == proEvidence.Value);
    Check(company.Address == proEvidence.Address && company.Latitude == 35.72 && company.Longitude == 51.42 && company.City == "تهران" && company.CategoryId != null, "pro coordinates and category");
    var proTwo = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/pro-two", Phones = ["09120000021"] }, proEvidence with { Address = null, Latitude = double.NaN, Longitude = 300, City = "" }, default);
    Check(proTwo.Party == AdvertisementPartyKind.Business, "same profile linked despite shared phone");
    db.ChangeTracker.Clear();
    company = await db.Organizations.SingleAsync(x => x.SourceUrl == proEvidence.Value);
    Check(company.Address == proEvidence.Address && company.Latitude == 35.72 && company.Longitude == 51.42, "invalid location does not erase existing");
    Check(await db.AdvertisementPartyLinks.CountAsync(x => x.OrganizationId == company.Id) == 2, "two ads one organization");
    var invalidGeo = await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/pro-invalid-geo", Phones = ["09120000022"] },
        proEvidence with { Value = "https://divar.ir/pro/INVALIDGEO", Latitude = 91, Longitude = 51 }, default);
    Check(invalidGeo.Party == AdvertisementPartyKind.Business, "pro with invalid geo saved");
    db.ChangeTracker.Clear();
    var geoCompany = await db.Organizations.SingleAsync(x => x.SourceUrl == "https://divar.ir/pro/INVALIDGEO");
    Check(geoCompany.Latitude == null && geoCompany.Longitude == null, "invalid coordinates discarded as pair");
    db.ChangeTracker.Clear();
    var concurrentOne = await store.SaveAsync(data with { Url = "https://divar.ir/v/a/concurrent-one", Phones = ["09120000023"] }, default);
    var concurrentTwo = await store.SaveAsync(data with { Url = "https://divar.ir/v/a/concurrent-two", Phones = ["09120000024"] }, default);
    var concurrentEvidence = proEvidence with { Value = "https://divar.ir/pro/CONCURRENT" };
    async Task<AdvertisementPartyKind> LinkInSeparateContext(Guid adId)
    {
        await using var separate = new EllamDbContext(options);
        return await new AdvertisementPartyLinker(separate).LinkAsync(adId, concurrentEvidence, default);
    }
    var concurrentResults = await Task.WhenAll(LinkInSeparateContext(concurrentOne.AdvertisementId!.Value), LinkInSeparateContext(concurrentTwo.AdvertisementId!.Value));
    Check(concurrentResults.All(x => x == AdvertisementPartyKind.Business), "concurrent profile links");
    db.ChangeTracker.Clear();
    Check(await db.Organizations.CountAsync(x => x.SourceUrl == concurrentEvidence.Value) == 1, "concurrent profile creates one organization");
    await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER [TestFailContact] ON [Contacts] AFTER INSERT AS THROW 51000, 'fixture contact failure', 1;");
    try
    {
        await importer.ImportAsync(data with { Url = "https://divar.ir/v/a/import-rollback", Phones = ["09120000013"] }, person, default);
        throw new Exception("Expected fixture insert failure");
    }
    catch (Microsoft.EntityFrameworkCore.DbUpdateException) { }
    db.ChangeTracker.Clear();
    Check(!await db.SourceAdvertisements.AnyAsync(x => x.ExternalId == "import-rollback"), "link failure rolls back advertisement");
    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER [TestFailContact]");
    Console.WriteLine("Divar SQL checks passed");
}
finally { await db.Database.EnsureDeletedAsync(); }
