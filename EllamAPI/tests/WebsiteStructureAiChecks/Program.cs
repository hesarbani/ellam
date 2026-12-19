using System.Net;
using System.Text.Json;
using EllamAPI;
using Application;
using Domain;
using EllamAPI.BackgroundJobs;

const string url = "https://example.test/business/123";
const string sample = "{\"name\":\"[redacted]\",\"telephone\":\"[redacted]\"}";
var proposal = new { fields = new[] { new { name = "name", method = "jsonld", selector = "$.name", evidence = "\"name\":\"[redacted]\"" } } };
string Wrap(object value) => JsonSerializer.Serialize(new { done = true, message = new { content = JsonSerializer.Serialize(value) } });
var fake = new FakeHandler(Wrap(proposal));
var analyzer = new WebsiteStructureAiAnalyzer(fake);
var result = await analyzer.AnalyzeAsync(url, sample, new("Ollama", "mock", null, "http://127.0.0.1:11434"), false, default);
if (!WebsiteProfileRules.IsValid(result.RulesJson) || result.Evidence.Count != 1 || fake.Calls != 1) throw new Exception("Valid proposal or model call failed.");
try { await analyzer.AnalyzeAsync(url, sample, new("OpenAI", "mock", "key", null), false, default); throw new Exception("Missing consent accepted."); } catch (BusinessPageAiException) { }
if (fake.Calls != 1) throw new Exception("External call before consent.");
var batch = Enumerable.Range(0, 30).Select(i => new WebsiteStructureSample($"https://example.test/business/{i}", "<main>\n<div class=\"business-title\">", "")).ToArray();
var css = new { fields = new[] { new { name = "name", method = "css", selector = "div.business-title", evidence = "<div class=\"business-title\">" } } };
var batchAnalyzer = new WebsiteStructureAiAnalyzer(new FakeHandler(Wrap(css)));
var batchResult = await batchAnalyzer.AnalyzeBatchAsync("https://example.test/", batch, new("Ollama", "mock", null, "http://127.0.0.1:11434"), false, default);
if (!WebsiteProfileRules.IsValid(batchResult.RulesJson) || !batchResult.RulesJson.Contains("div.business-title")) throw new Exception("Batch DOM rule rejected.");
var fabricatedCss = new { fields = new[] { new { name = "name", method = "css", selector = "div.not-present", evidence = "<div class=\"business-title\">" } } };
try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(fabricatedCss)), "https://example.test/", JsonSerializer.Serialize(batch), "Ollama"); throw new Exception("Fabricated CSS accepted."); } catch (BusinessPageAiException) { }
var misplacedEvidenceSample = "{\"business\":{\"telephone\":\"111\"},\"advert\":{\"telephone\":\"222\"}}";
var misplacedEvidence = new { fields = new[] { new { name = "phone", method = "jsonld", selector = "$.business.telephone", evidence = "\"telephone\":\"222\"" } } };
var corrected = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(misplacedEvidence)), url, misplacedEvidenceSample, "Ollama");
if (corrected.Evidence.Single().Evidence != "\"telephone\":\"111\"") throw new Exception("Server did not replace unrelated model evidence with actual selected value.");
var insecureBatch = new[] { new WebsiteStructureSample("http://example.test:443/business/1", "<div class=\"business-title\">", "") };
try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(css)), "https://example.test/", JsonSerializer.Serialize(insecureBatch), "Ollama"); throw new Exception("Insecure sample accepted as same origin."); } catch (BusinessPageAiException) { }
var source = new DiscoverySource { BaseUrl = "https://example.test/", Status = SourceReviewStatus.Approved };
var profile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, RulesJson = """
{"schemaVersion":1,"pageTypes":[{"name":"business","urlPrefix":"/business"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonld","selector":"$.telephone"}]}
""" };
var observations = Enumerable.Range(1, 3).Select(i => new PreviewObservation($"https://example.test/business/{i}", "", [$"0210000000{i}"], null, "unknown", "unknown", BusinessName:$"Business {i}", IsBusinessDetail:true, ProfileJsonDocuments:[$"{{\"@type\":\"LocalBusiness\",\"name\":\"Business {i}\",\"telephone\":\"0210000000{i}\"}}"])) .ToArray();
if (!SiteStructureValidation.CanAutoApprove(profile, source, observations)) throw new Exception("Three independently matched businesses rejected.");
var successValidation = SiteStructureValidation.Evaluate(profile, source, observations);
if (successValidation.Code != "VALIDATED" || successValidation.SampleCount != 3 || successValidation.ConfirmedCount != 3) throw new Exception("Validation success diagnostics missing.");
var uncheckedWebsite = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, RulesJson = """
{"schemaVersion":1,"pageTypes":[{"name":"business","urlPrefix":"/business"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"},{"name":"phone","method":"jsonld","selector":"$.telephone"},{"name":"website","method":"jsonld","selector":"$.url"}]}
""" };
if (SiteStructureValidation.CanAutoApprove(uncheckedWebsite, source, observations)) throw new Exception("Unchecked website was automatically approved.");
if (SiteStructureValidation.Evaluate(uncheckedWebsite, source, observations).Code != "FIELD_UNVERIFIABLE") throw new Exception("Unverifiable fields reason missing.");
var withWebsite = observations.Select((x, i) => x with { Website = $"https://business{i}.test/", ProfileJsonDocuments = [$"{{\"@type\":\"LocalBusiness\",\"name\":\"Business {i + 1}\",\"telephone\":\"0210000000{i + 1}\",\"url\":\"https://business{i}.test/\"}}"] }).ToArray();
if (!SiteStructureValidation.Evaluate(uncheckedWebsite, source, withWebsite).Validated) throw new Exception("Supported independently verified extra field rejected.");
if (SiteStructureValidation.Evaluate(uncheckedWebsite, source, withWebsite.Select((x, i) => i == 0 ? x with { Website = "https://different.test/" } : x).ToArray()).Code != "FIELD_MISMATCH") throw new Exception("Conflicting website accepted.");
var unsupported = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, RulesJson = uncheckedWebsite.RulesJson.Replace("\"website\"", "\"latitude\"") };
if (SiteStructureValidation.Evaluate(unsupported, source, withWebsite).Code != "UNSUPPORTED_FIELDS") throw new Exception("Unsupported field accepted.");
if (SiteStructureValidation.CanAutoApprove(profile, source, observations.Take(2).ToArray())) throw new Exception("Insufficient evidence accepted.");
if (SiteStructureValidation.Evaluate(profile, source, observations.Take(2).ToArray()).Code != "INSUFFICIENT_SAMPLES") throw new Exception("Insufficient samples reason missing.");
if (SiteStructureValidation.CanAutoApprove(profile, source, observations.Select(x => x with { BusinessName = "Same Business" }).ToArray())) throw new Exception("Conflicting names accepted.");
if (SiteStructureValidation.Evaluate(profile, source, observations.Select(x => x with { BusinessName = "Same Business" }).ToArray()).Code != "NAME_MISMATCH") throw new Exception("Name mismatch reason missing.");
if (SiteStructureValidation.Evaluate(profile, source, observations.Select(x => x with { Phones = ["02199999999"] }).ToArray()).Code != "CONTACT_MISMATCH") throw new Exception("Contact mismatch reason missing.");
if (SiteStructureValidation.CanAutoApprove(profile, source, observations.Select((x, i) => i == 0 ? x with { IsBusinessDetail = false } : x).ToArray())) throw new Exception("False positive accepted.");
var structured = observations.Select(x => x with { IsBusinessDetail = false, StructuredEntities = [new PreviewStructuredEntity("organization", x.SourceUrl, [new ExtractedFieldInput("name", x.BusinessName!, null, x.BusinessName!, "jsonld", null), new ExtractedFieldInput("telephone", x.Phones[0], null, x.Phones[0], "jsonld", null)])] }).ToArray();
if (!SiteStructureValidation.CanAutoApprove(profile, source, structured)) throw new Exception("Explicit page-associated structured businesses rejected.");
if (SiteStructureValidation.CanAutoApprove(profile, source, structured.Select((x, i) => i == 0 ? x with { StructuredEntities = [x.StructuredEntities![0] with { SourceEntityKey = "https://example.test/other" }] } : x).ToArray())) throw new Exception("Unrelated entity accepted.");
if (SiteStructureValidation.CanAutoApprove(profile, source, structured.Select((x, i) => i == 0 ? x with { StructuredEntities = [x.StructuredEntities![0], x.StructuredEntities![0]] } : x).ToArray())) throw new Exception("Ambiguous entity accepted.");
var fabricatedEvidence = new { fields = new[] { new { name = "name", method = "jsonld", selector = "$.name", evidence = "fabricated" } } };
if (WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(fabricatedEvidence)), url, sample, "Ollama").Evidence.Single().Evidence != "\"name\":\"[redacted]\"") throw new Exception("Server did not reconstruct evidence from sample.");
var partlyValid = new { fields = new[] {
    new { name = "name", method = "jsonld", selector = "$.name", evidence = "\"name\":\"[redacted]\"" },
    new { name = "phone", method = "jsonld", selector = "$.missing", evidence = "\"telephone\":\"[redacted]\"" }
} };
var partial = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(partlyValid)), url, sample, "Ollama");
if (partial.Evidence.Count != 1 || partial.Evidence[0].Name != "name" || partial.RulesJson.Contains("$.missing")) throw new Exception("Invalid field should be rejected without discarding valid evidence.");
var repeatedFields = new { fields = Enumerable.Range(0, 15).Select(_ => new { name = "name", method = "jsonld", selector = "$.name", evidence = "" }).ToArray() };
var repeatedResult = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(repeatedFields)), url, sample, "Ollama");
if (repeatedResult.Evidence.Count != 1 || repeatedResult.Evidence[0].Evidence != "\"name\":\"[redacted]\"") throw new Exception("Repeated identical fields or reconstructed empty evidence failed.");
var conflictingFields = new { fields = new[] {
    new { name = "name", method = "jsonld", selector = "$.name", evidence = "\"name\":\"[redacted]\"" },
    new { name = "name", method = "jsonld", selector = "$.telephone", evidence = "\"telephone\":\"[redacted]\"" },
    new { name = "phone", method = "jsonld", selector = "$.telephone", evidence = "\"telephone\":\"[redacted]\"" }
} };
var conflictResult = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(conflictingFields)), url, sample, "Ollama");
if (conflictResult.Evidence.Count != 1 || conflictResult.Evidence[0].Name != "phone") throw new Exception("Conflicting name selectors must be removed while valid fields remain.");
try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(new { fields = Array.Empty<object>() })), url, sample, "Ollama"); throw new Exception("Empty fields must have a clear failure."); } catch (SiteStructureAiException ex) when (ex.Code == "NO_STRUCTURE_FIELDS") { }
foreach (var value in new object[] { new { fields = new[] { new { name = "name", method = "css", selector = "script", evidence = "\"name\":\"[redacted]\"" } } }, new { fields = new[] { new { name = "name", method = "jsonld", selector = "$.foo.name", evidence = "\"name\":\"[redacted]\"" } } } })
{
    try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(value)), url, sample, "Ollama"); throw new Exception("Invalid proposal accepted."); } catch (BusinessPageAiException) { }
}
var settings = new AiConnectionSettings("Ollama", "mock", null, "http://127.0.0.1:11434");
foreach (var (handler, expected) in new (HttpMessageHandler, string)[]
{
    (new DiagnosticHandler(HttpStatusCode.Unauthorized, "secret response"), "STRUCTURE_AI_HTTP_401"),
    (new DiagnosticHandler((HttpStatusCode)429, "secret response"), "STRUCTURE_AI_HTTP_429"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{invalid"), "STRUCTURE_AI_MALFORMED_JSON"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{}"), "STRUCTURE_AI_MISSING_FIELD"),
    (new DiagnosticHandler(HttpStatusCode.OK, "[]"), "STRUCTURE_AI_INVALID_SHAPE"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{\"status\":\"incomplete\"}"), "STRUCTURE_AI_INCOMPLETE_UNKNOWN"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"max_output_tokens\"}}"), "STRUCTURE_AI_INCOMPLETE_MAX_OUTPUT_TOKENS"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"content_filter\"}}"), "STRUCTURE_AI_INCOMPLETE_CONTENT_FILTER"),
    (new DiagnosticHandler(HttpStatusCode.OK, "{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"secret response\"}}"), "STRUCTURE_AI_INCOMPLETE_UNKNOWN"),
    (new DiagnosticHandler(new HttpRequestException("secret transport detail")), "STRUCTURE_AI_CONNECTION"),
    (new DiagnosticHandler(new TaskCanceledException("secret timeout detail")), "STRUCTURE_AI_TIMEOUT")
})
{
    try {
        if (expected.StartsWith("STRUCTURE_AI_INCOMPLETE_", StringComparison.Ordinal))
            WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(((DiagnosticHandler)handler).Payload), url, sample, "OpenAI");
        else await new WebsiteStructureAiAnalyzer(handler).AnalyzeAsync(url, sample, settings, false, default);
        throw new Exception("Expected diagnostic failure."); }
    catch (SiteStructureAiException ex) { if (ex.Code != expected || ex.Message != expected || ex.ToString().Contains("secret", StringComparison.OrdinalIgnoreCase)) throw new Exception("Unsafe or incorrect diagnostic code."); }
}
var listingSamples = JsonSerializer.Serialize(new[] { new WebsiteStructureSample("https://example.test/list/1", "<a class=\"card\">", "") });
foreach (var (kind, field) in new[] { ("Listing", "detail_link"), ("Category", "category_link") })
{
    var classified = new { pageType = kind, fields = new[] { new { name = field, method = "css", selector = "a.card", evidence = "<a class=\"card\">" } } };
    var parsed = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(classified)), "https://example.test/list", listingSamples, "Ollama", "Unknown");
    if (parsed.PageType != kind || !parsed.RulesJson.Contains(kind) || !parsed.RulesJson.Contains(field)) throw new Exception("Unknown classification was not retained.");
}
var classifiedBusiness = new { pageType = "BusinessDetail", fields = new[] { new { name = "name", method = "jsonld", selector = "$.name", evidence = "\"name\":\"[redacted]\"" } } };
if (WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(classifiedBusiness)), url, sample, "Ollama", "Unknown").PageType != "BusinessDetail") throw new Exception("Business classification lost.");
foreach (var badType in new[] { "Unknown", "Other", "listing" })
{
    var unclassified = new { pageType = badType, fields = Array.Empty<object>() };
    try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(unclassified)), url, sample, "Ollama", "Unknown"); throw new Exception("Uncertain type accepted."); } catch (SiteStructureAiException ex) when (ex.Code == "STRUCTURE_AI_PAGE_TYPE_UNKNOWN") { }
}
var wrongClassFields = new { pageType = "Listing", fields = new[] { new { name = "name", method = "css", selector = "a.card", evidence = "<a class=\"card\">" } } };
try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(wrongClassFields)), "https://example.test/list", listingSamples, "Ollama", "Unknown"); throw new Exception("Wrong fields accepted for predicted type."); } catch (BusinessPageAiException) { }
foreach (var (kind, field) in new[] { ("Listing", "detail_link"), ("Category", "category_link") })
{
    var linkProposal = new { fields = new[] { new { name = field, method = "css", selector = "a.card", evidence = "<a class=\"card\">" } } };
    var parsed = WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(linkProposal)), "https://example.test/list", listingSamples, "Ollama", kind);
    if (!WebsiteProfileRules.IsValid(parsed.RulesJson) || !parsed.RulesJson.Contains(field)) throw new Exception($"{kind} link rule rejected.");
    var unsafeSelector = new { fields = new[] { new { name = field, method = "css", selector = "div.card", evidence = "<a class=\"card\">" } } };
    try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(unsafeSelector)), "https://example.test/list", listingSamples, "Ollama", kind); throw new Exception("Non-link selector accepted."); } catch (BusinessPageAiException) { }
}
try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(Wrap(css)), "https://example.test/list", listingSamples, "Ollama", "Listing"); throw new Exception("Business field accepted in listing."); } catch (BusinessPageAiException) { }
var listingProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, RulesJson = """
{"schemaVersion":1,"pageTypes":[{"name":"Listing","urlPrefix":"/list"}],"fields":[{"name":"detail_link","method":"css","selector":"a.doctor"}]}
""" };
var listingObservations = Enumerable.Range(1, 3).Select(i => new PreviewObservation($"https://example.test/list/{i}", "", [], null, "unknown", "unknown",
    CategoryListingLinks: [new PreviewCategoryListingLink($"https://example.test/business/{i}")],
    ProfileLinkValues: new() { ["detail_link"] = [new PreviewLink("Doctor", $"https://example.test/business/{i}")] })).ToArray();
if (!SiteStructureValidation.EvaluateLinks(listingProfile, source, listingObservations).Validated) throw new Exception("Independent listing evidence rejected.");
if (SiteStructureValidation.EvaluateLinks(listingProfile, source, listingObservations.Select(x => x with { CategoryListingLinks = [] }).ToArray()).Code != "PAGE_TYPE_UNVERIFIABLE") throw new Exception("Unverified listing accepted.");
if (SiteStructureValidation.EvaluateLinks(listingProfile, source, listingObservations.Select(x => x with { CategoryListingLinks = [], CategoryPaths = [[new PreviewCategorySegment("Category", "https://example.test/category/1")]] }).ToArray()).Code != "PAGE_TYPE_MISMATCH") throw new Exception("Category page accepted as listing.");
if (SiteStructureValidation.EvaluateLinks(listingProfile, source, listingObservations.Select(x => x with { IsBusinessDetail = true }).ToArray()).Code != "PAGE_TYPE_MISMATCH") throw new Exception("Wrong page type accepted.");
if (SiteStructureValidation.EvaluateLinks(listingProfile, source, listingObservations.Select((x, i) => i == 0 ? x with { ProfileLinkValues = new() { ["detail_link"] = [new PreviewLink("Bad", "https://evil.test/business/1")] } } : x).ToArray()).Code != "FIELD_MISMATCH") throw new Exception("External link accepted.");
if (SiteStructureValidation.EvaluateLinks(listingProfile, source, [listingObservations[0], listingObservations[0], listingObservations[0]]).Validated) throw new Exception("Duplicate samples accepted.");
var categoryProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = source.Revision, RulesJson = """
{"schemaVersion":1,"pageTypes":[{"name":"Category","urlPrefix":"/category"}],"fields":[{"name":"category_link","method":"css","selector":"a.category"}]}
""" };
var categoryObservations = Enumerable.Range(1, 3).Select(i => new PreviewObservation($"https://example.test/category/{i}", "", [], null, "unknown", "unknown",
    CategoryPaths: [[new PreviewCategorySegment("Category", $"https://example.test/subcategory/{i}")]],
    ProfileLinkValues: new() { ["category_link"] = [new PreviewLink("Category", $"https://example.test/subcategory/{i}")] })).ToArray();
if (!SiteStructureValidation.EvaluateLinks(categoryProfile, source, categoryObservations).Validated) throw new Exception("Independent category evidence rejected.");
if (SiteStructureValidation.EvaluateLinks(categoryProfile, source, categoryObservations.Select(x => x with { CategoryPaths = [] }).ToArray()).Code != "PAGE_TYPE_UNVERIFIABLE") throw new Exception("Unverified category accepted.");
if (SiteStructureValidation.EvaluateLinks(categoryProfile, source, categoryObservations.Select(x => x with { CategoryListingLinks = [new PreviewCategoryListingLink("https://example.test/business/1")] }).ToArray()).Code != "PAGE_TYPE_MISMATCH") throw new Exception("Listing page accepted as category.");
foreach (var (errorBody, code) in new[] {
    ("[]", "STRUCTURE_AI_HTTP_400"),
    ("{\"error\":\"sensitive\"}", "STRUCTURE_AI_HTTP_400"),
    ("{\"error\":{\"code\":\"PRIVATE_TOKEN\"}}", "STRUCTURE_AI_HTTP_400"),
    ("{\"error\":{\"code\":\"context_length_exceeded\"}}", "STRUCTURE_AI_CONTEXT_LIMIT"),
    ("{\"error\":{\"code\":\"model_not_found\"}}", "STRUCTURE_AI_MODEL_NOT_FOUND")
})
{
    var local = new WebsiteStructureAiAnalyzer(new DiagnosticHandler(HttpStatusCode.BadRequest, errorBody));
    try { await local.AnalyzeAsync(url, sample, new("OpenAICompatible","fixture",null,"http://127.0.0.1:8080/v1"),false,default); throw new Exception("Bad request accepted"); }
    catch (SiteStructureAiException ex) when (ex.Code == code && !ex.Retryable) { }
}
if (!new SiteStructureAiException("STRUCTURE_AI_HTTP_429").Retryable ||
    new SiteStructureAiException("STRUCTURE_AI_HTTP_429", true).Retryable ||
    new SiteStructureAiException("STRUCTURE_AI_INCOMPLETE_LENGTH").Retryable)
    throw new Exception("Unexpected retry policy.");
Console.WriteLine("Website structure AI checks passed.");
sealed class FakeHandler(string response) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) }); }
}


sealed class DiagnosticHandler : HttpMessageHandler
{
    private readonly HttpStatusCode status;
    private readonly string body = "";
    public string Payload => body;
    private readonly Exception? error;
    public DiagnosticHandler(HttpStatusCode status, string body) { this.status = status; this.body = body; }
    public DiagnosticHandler(Exception error) { this.error = error; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => error is not null ? Task.FromException<HttpResponseMessage>(error) : Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
}
