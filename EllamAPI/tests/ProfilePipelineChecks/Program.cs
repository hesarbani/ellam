using Application;
using Domain;
using EllamAPI.BackgroundJobs;

var source = new DiscoverySource { BaseUrl = "https://example.com/", Status = SourceReviewStatus.Approved, Revision = 2 };
var profile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = 2, IsActive = true, ApprovedAt = DateTimeOffset.UtcNow, ApprovedBy = "test", RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/business"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonld","selector":"$.telephone"}]}""" };
var url = "https://example.com/business/12";
var page = new PreviewObservation(url, "title", [], null, "unknown", "requires_policy_check");
var result = WebsiteProfileExecutor.Execute(profile, source, url, ["""{"name":"Example Business","telephone":"02112345678"}"""]);
var mapped = ProfileBusinessMapper.Apply(page, result);
if (!mapped.IsBusinessDetail || mapped.BusinessName != "Example Business" || mapped.Phones.Single() != "02112345678") throw new Exception("JSON-LD profile did not classify and extract.");
foreach (var type in new[] { "Physician", "https://schema.org/Physician", "MedicalClinic" })
{
    var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["@type"] = type, ["name"] = "Doctor", ["telephone"] = "02112345678" });
    if (!ProfileBusinessMapper.Apply(page, WebsiteProfileExecutor.Execute(profile, source, url, [json])).IsBusinessDetail) throw new Exception($"Medical JSON-LD type {type} was rejected.");
}
if (ProfileBusinessMapper.Apply(page, WebsiteProfileExecutor.Execute(profile, source, url, ["""{"@type":"Person","name":"Patient","telephone":"02112345678"}"""])).IsBusinessDetail) throw new Exception("Person JSON-LD accepted as a business.");
var broadRules = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"}]}""";
var broadProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, IsActive = true, ApprovedBy = "test", ApprovedAt = DateTimeOffset.UtcNow, RulesJson = broadRules };
if (WebsiteProfileScope.Key(profile.RulesJson) == WebsiteProfileScope.Key(broadRules)) throw new Exception("Different scopes share a key.");
if (WebsiteProfileScope.Select([broadProfile, profile], source, url)?.Id != profile.Id) throw new Exception("Most specific active profile was not selected.");
var conflictingProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, IsActive = true, ApprovedBy = "test", ApprovedAt = DateTimeOffset.UtcNow, RulesJson = profile.RulesJson };
if (WebsiteProfileScope.Select([profile, conflictingProfile], source, url) is not null) throw new Exception("Ambiguous profiles should not be selected.");
var listingProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, IsActive = true, ApprovedBy = "test", ApprovedAt = DateTimeOffset.UtcNow, RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"Listing","urlPrefix":"/business"}],"fields":[{"name":"detail_link","method":"css","selector":"a.doctor"}]}""" };
var categoryProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, IsActive = true, ApprovedBy = "test", ApprovedAt = DateTimeOffset.UtcNow, RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"Category","urlPrefix":"/business"}],"fields":[{"name":"category_link","method":"css","selector":"a.category"}]}""" };
var oldKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new[] { "/business" }))));
if (WebsiteProfileScope.Key(profile.RulesJson) != oldKey || WebsiteProfileScope.Key(listingProfile.RulesJson) == oldKey || WebsiteProfileScope.Key(categoryProfile.RulesJson) == WebsiteProfileScope.Key(listingProfile.RulesJson)) throw new Exception("Type-aware keys or legacy compatibility failed.");
if (WebsiteProfileScope.Select([profile, listingProfile, categoryProfile], source, url, "BusinessDetail")?.Id != profile.Id || WebsiteProfileScope.Select([profile, listingProfile, categoryProfile], source, url, "Listing")?.Id != listingProfile.Id || WebsiteProfileScope.Select([profile, listingProfile, categoryProfile], source, url, "Category")?.Id != categoryProfile.Id) throw new Exception("Typed profile routing failed.");
if (WebsiteProfileScope.Select([profile, listingProfile, categoryProfile], source, url) is not null) throw new Exception("Unknown page type selected ambiguous rules.");
if (WebsiteProfileScope.Select([listingProfile], source, url, "Category") is not null) throw new Exception("Mismatched type selected.");
if (WebsiteProfileScope.Select([listingProfile], source, url) is not null) throw new Exception("Directory rules selected without known page type.");
var css = page with { ProfileCssValues = new() { ["name"] = ["One", "Other"], ["phone"] = ["02112345678"] } };
if (ProfileBusinessMapper.Apply(css, result with { Values = [] }).IsBusinessDetail) throw new Exception("Ambiguous listing classified as a business.");
if (ProfileBusinessMapper.Apply(page with { ProfileCssValues = new() { ["name"] = ["One"] } }, result with { Values = [] }).IsBusinessDetail) throw new Exception("A name alone is not sufficient.");
profile.IsActive = false;
if (ProfileBusinessMapper.Apply(page, WebsiteProfileExecutor.Execute(profile, source, url, ["""{"name":"Example Business","telephone":"02112345678"}"""])).IsBusinessDetail) throw new Exception("Inactive rules applied.");
if (args.Length > 0)
{
    var documents = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[0]))!;
    source.BaseUrl = "https://avval.ir/"; profile.IsActive = true;
    profile.RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/profile"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonld","selector":"$.telephone[0]"},{"name":"address","method":"jsonld","selector":"$.address.streetAddress"}]}""";
    var actualUrl = "https://avval.ir/profile/1bc8c/example";
    var actual = ProfileBusinessMapper.Apply(page with { SourceUrl = actualUrl }, WebsiteProfileExecutor.Execute(profile, source, actualUrl, documents));
    if (!actual.IsBusinessDetail || actual.Phones.Length < 2 || actual.Address is null) throw new Exception("Real avval JSON-LD did not yield a business with both phones and address.");
    Console.WriteLine($"Actual avval JSON-LD: business detected, {actual.Phones.Length} phone numbers and address.");
}
Console.WriteLine("Profile pipeline mapping checks passed.");
