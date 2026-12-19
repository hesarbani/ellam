using System.Text.Json;
using EllamAPI;

const string page = "کلینیک میلاد غرب — نشانی: تهران، خیابان آزادی — وب‌سایت: https://milad.example";
static byte[] Response(object result, bool done = true, string reason = "stop") => JsonSerializer.SerializeToUtf8Bytes(new { done, done_reason = reason, message = new { content = JsonSerializer.Serialize(result) } });
static void Reject(byte[] payload, string text)
{
    try { BusinessPageAiAnalyzer.ParseResponse(payload, text); }
    catch (BusinessPageAiException) { return; }
    throw new Exception("Invalid response was accepted.");
}
var valid = Response(new { suggestions = new[] { new { key = "address", value = "تهران، خیابان آزادی", evidence = "نشانی: تهران، خیابان آزادی" } } });
var result = BusinessPageAiAnalyzer.ParseResponse(valid, page);
if (result.Count != 1 || result[0].Value != "تهران، خیابان آزادی") throw new Exception("Valid suggestion rejected.");
Reject(Response(new { suggestions = new[] { new { key = "address", value = "شیراز", evidence = "نشانی: تهران، خیابان آزادی" } } }), page);
Reject(Response(new { suggestions = new[] { new { key = "address", value = "تهران", evidence = "نشانی: تهران، خیابان آزادی جدید" } } }), page);
Reject(Response(new { suggestions = new[] { new { key = "unknown", value = "تهران", evidence = "تهران" } } }), page);
Reject(Response(new { suggestions = new[] { new { key = "city", value = "تهران", evidence = "تهران" }, new { key = "city", value = "تهران", evidence = "تهران" } } }), page);
Reject(Response(new { suggestions = Array.Empty<object>() }, false), page);
Reject(Response(new { suggestions = Array.Empty<object>() }, true, "length"), page);
Reject("{}"u8.ToArray(), page);
Reject(new byte[65537], page);
var openAi = new AiConnectionSettings("OpenAI", "test-model", "test-key", null);
if (BusinessPageAiAnalyzer.IsProviderAllowed(openAi, false) || BusinessPageAiAnalyzer.IsProviderAllowed(openAi, true)) throw new Exception("Cloud provider accepted.");
if (BusinessPageAiAnalyzer.IsProviderAllowed(new AiConnectionSettings("Ollama", "test", null, "http://8.8.8.8:11434"), false) ||
    !BusinessPageAiAnalyzer.IsProviderAllowed(new AiConnectionSettings("Ollama", "test", null, "http://127.0.0.1:11434"), false)) throw new Exception("Local address restriction failed.");
try { await new BusinessPageAiAnalyzer(new AiSettingsStore()).AnalyzeAsync(page, openAi, false, CancellationToken.None); throw new Exception("External request was allowed without consent."); }
catch (BusinessPageAiException) { }
var openAiResult = JsonSerializer.SerializeToUtf8Bytes(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(new { suggestions = new[] { new { key = "city", value = "تهران", evidence = "تهران، خیابان آزادی" } } }) } } } } });
if (BusinessPageAiAnalyzer.ParseResponse(openAiResult, page, "OpenAI").Single().Value != "تهران") throw new Exception("Valid OpenAI response rejected.");
var compatible = JsonSerializer.SerializeToUtf8Bytes(new { choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(new { suggestions = new[] { new { key = "city", value = "تهران", evidence = "تهران، خیابان آزادی" } } }) } } } });
if (BusinessPageAiAnalyzer.ParseResponse(compatible, page, "OpenAICompatible").Single().Value != "تهران") throw new Exception("Compatible response rejected.");
if (!BusinessPageAiAnalyzer.IsProviderAllowed(new AiConnectionSettings("OpenAICompatible", "test", "local", "http://192.168.1.70:8000/v1"), false) || BusinessPageAiAnalyzer.IsProviderAllowed(new AiConnectionSettings("OpenAICompatible", "test", "local", "http://8.8.8.8:8000/v1"), false)) throw new Exception("Compatible provider scope validation failed.");
foreach (var (key, value) in new[] {
    ("longitude", "۱۸۱"), ("latitude", "-90.01"), ("email", "not-mail"),
    ("phone", "1211"), ("website", "javascript:alert(1)"), ("imageUrl", "https://user:pass@example.com/")
})
    Reject(Response(new { suggestions = new[] { new { key, value, evidence = value } } }), value);
foreach (var (key, value) in new[] {
    ("longitude", "۵۱٫۴۲"), ("latitude", "-90.00"), ("phone", "+۹۸ ۲۱ ۱۲۳۴۵۶۷۸"),
    ("email", "info@example.test"), ("website", "https://example.test/clinic")
})
{
    var item = Response(new { suggestions = new[] { new { key, value, evidence = value } } });
    if (BusinessPageAiAnalyzer.ParseResponse(item, value).Single().Value != value) throw new Exception("Verbatim evidence changed");
}
Reject(Response(new { suggestions = new[] { new { key="city", value=page, evidence=page, extra=true } } }), page);
Console.WriteLine("BusinessPageAiChecks passed.");

// The parser tests use no settings, network, database or real model.
namespace EllamAPI
{
    public sealed record AiConnectionSettings(string Provider, string Model, string? ApiKey, string? LocalAddress);
    public sealed class AiSettingsStore { public Task<AiConnectionSettings?> GetForAnalysisAsync(CancellationToken ct) => Task.FromResult<AiConnectionSettings?>(null); }
}
