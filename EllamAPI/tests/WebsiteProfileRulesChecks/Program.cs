using Application;
using Domain;

string valid = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/business/"}],"fields":[{"name":"phone","method":"css","selector":".phone"}]}""";
if (!WebsiteProfileRules.IsValid(valid)) throw new Exception("Valid declarative profile rejected.");
string[] invalid = ["{}", "null", "{", """{"schemaVersion":1,"pageTypes":[],"fields":[],"script":"execute"}""", """{"schemaVersion":1,"schemaVersion":1,"pageTypes":[],"fields":[]}""", """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"//outside"}],"fields":[]}""", """{"schemaVersion":1,"pageTypes":[],"fields":[{"name":"phone","method":"python","selector":"print(1)"}]}""", """{"schemaVersion":1,"pageTypes":[],"fields":[{"name":"phone","method":"css","selector":"x"},{"name":"PHONE","method":"css","selector":"y"}]}"""];
foreach (var input in invalid) if (WebsiteProfileRules.IsValid(input)) throw new Exception("Invalid profile accepted: " + input);
var source = new DiscoverySource { BaseUrl = "https://example.test/", Status = SourceReviewStatus.Approved, Revision = 2 };
var profile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = 2, IsActive = true, ApprovedBy = "admin", ApprovedAt = DateTimeOffset.UtcNow,
    RulesJson = """{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/business/"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonpath","selector":"$.contacts[0].phone"},{"name":"cssField","method":"css","selector":".name"},{"name":"unsupportedPath","method":"jsonpath","selector":"$..name"}]}""" };
string[] documents = ["""{"name":"Example","contacts":[{"phone":"123"}]}"""];
var result = WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents);
if (!result.Applicable || result.Values.Count != 2 || result.Values[1].Value != "123" || result.UnsupportedFields.Count != 2) throw new Exception("Extraction or unsupported fields incorrect.");
foreach (var url in new[] { "https://evil.test/business/1", "https://example.test:444/business/1", "https://example.test/other", "http://example.test/business/1" })
    if (WebsiteProfileExecutor.Execute(profile, source, url, documents).Applicable) throw new Exception("Profile applied outside source/page scope: " + url);
profile.IsActive = false;
if (WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents).Applicable) throw new Exception("Inactive profile applied.");
profile.IsActive = true; source.Revision++;
if (WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents).Applicable) throw new Exception("Stale profile applied.");
source.Revision--; source.BaseUrl = "https://example.test/business";
foreach (var url in new[] { "https://example.test/businesses/1", "https://example.test/business%2fother", "https://example.test/business/%252fother", "https://example.test/business/%2e%2e/other", "https://user@example.test/business/1" })
    if (WebsiteProfileExecutor.Execute(profile, source, url, documents).Applicable) throw new Exception("Ambiguous or out-of-scope URL accepted: " + url);
if (!WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents).Applicable) throw new Exception("Valid source path rejected.");
source.BaseUrl = "http://example.test/business";
if (WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents).Applicable) throw new Exception("Insecure source URL accepted.");
source.BaseUrl = "https://example.test:444/business";
if (WebsiteProfileExecutor.Execute(profile, source, "https://example.test/business/1", documents).Applicable) throw new Exception("Non-default source port accepted.");
Console.WriteLine("Website profile rules checks passed.");
