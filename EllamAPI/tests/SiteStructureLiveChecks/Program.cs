using System.Text.Json;
using EllamAPI;
using Microsoft.Extensions.Configuration;

if (args.Length is < 2 or > 3 || args[0] is not ("--authorized" or "--authorized-batch")) throw new ArgumentException("Pass --authorized and sample path, or --authorized-batch, sample path and profile URL. This sends data to the configured provider and may incur costs.");
using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(args[1]));
string profileUrl;
WebsiteStructureSample[] samples;
if (args[0] == "--authorized-batch")
{
    if (args.Length != 3 || doc.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException("Batch and profile URL are required.");
    profileUrl = args[2];
    samples = doc.RootElement.Deserialize<WebsiteStructureSample[]>() ?? throw new ArgumentException("Invalid samples.");
    if (samples.Length is < 1 or > 30 || samples.Any(x => x.Html.Length > 3001 || x.JsonLd.Length > 2000)) throw new ArgumentException("Sample exceeds limits.");
}
else
{
    var html = doc.RootElement.GetProperty("html").GetString() ?? "";
    var json = doc.RootElement.GetProperty("jsonld").GetString() ?? "";
    if (html.Length > 3001 || json.Length > 2000) throw new ArgumentException("Sample exceeds limits.");
    profileUrl = "https://avval.ir/profile";
    samples = Enumerable.Range(1, 3).Select(i => new WebsiteStructureSample($"https://avval.ir/profile/example-{i}", html, json)).ToArray();
}
var settings = await new AiSettingsStore(new ConfigurationBuilder().AddEnvironmentVariables().Build()).GetForAnalysisAsync(default) ?? throw new InvalidOperationException("AI settings unavailable.");
try
{
    var result = await new WebsiteStructureAiAnalyzer(new SafeDiagnosticHandler(samples, profileUrl)).AnalyzeBatchAsync(profileUrl, samples, settings, true, default);
    Console.WriteLine($"Configured provider returned {result.Evidence.Count} validated field proposals across {samples.Length} samples; independent activation not tested.");
}
catch (SiteStructureAiException ex) { Console.WriteLine($"Provider test failed: {ex.Code}"); Environment.ExitCode = 1; }
catch (BusinessPageAiException) { Console.WriteLine("Provider test failed: analysis input or output was not valid."); Environment.ExitCode = 1; }

sealed class SafeDiagnosticHandler(IReadOnlyList<WebsiteStructureSample> samples, string profileUrl) : HttpMessageHandler
{
    private readonly HttpMessageInvoker transport = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await transport.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return response;
        try
        {
            using var outer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = outer.RootElement;
            var content = root.TryGetProperty("output", out var output)
                ? output.EnumerateArray().Where(x => x.GetProperty("type").GetString() == "message").SelectMany(x => x.GetProperty("content").EnumerateArray()).First(x => x.GetProperty("type").GetString() == "output_text").GetProperty("text").GetString()
                : root.GetProperty("message").GetProperty("content").GetString();
            using var inner = JsonDocument.Parse(content ?? "{}");
            var sampleJson = JsonSerializer.Serialize(samples, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            foreach (var field in inner.RootElement.GetProperty("fields").EnumerateArray())
            {
                var name = field.GetProperty("name").GetString();
                if (name is not ("name" or "phone" or "email" or "website" or "address" or "city" or "description" or "category" or "latitude" or "longitude" or "imageUrl")) name = "unknown";
                var wrapped = JsonSerializer.Serialize(new { done = true, message = new { content = JsonSerializer.Serialize(new { fields = new[] { field } }) } });
                try { WebsiteStructureAiAnalyzer.ParseResponse(System.Text.Encoding.UTF8.GetBytes(wrapped), profileUrl, sampleJson, "Ollama"); Console.WriteLine($"Field {name}: validated"); }
                catch (Exception ex) when (ex is BusinessPageAiException or SiteStructureAiException) { Console.WriteLine($"Field {name}: rejected"); }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { Console.WriteLine("Provider diagnostic: response structure unavailable."); }
        return response;
    }
    protected override void Dispose(bool disposing) { if (disposing) transport.Dispose(); base.Dispose(disposing); }
}
