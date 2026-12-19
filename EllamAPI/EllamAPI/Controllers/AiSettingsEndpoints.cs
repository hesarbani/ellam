using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace EllamAPI;

public static class AiSettingsEndpoints
{
    public static void MapAiSettingsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/settings/ai").RequireAuthorization(p => p.RequireRole(AppRoles.Owner));
        group.MapGet("/", async (AiSettingsStore store, CancellationToken ct) => {
            try { var s = await store.GetForAnalysisAsync(ct); var local = s?.LocalAddress is null ? null : new Uri(s.LocalAddress); return Results.Ok(new AiSettingsView(s?.Provider, s?.Model, s?.ApiKey is not null, local?.Host, local?.Port, s?.EmbeddingModel)); }
            catch (Exception ex) when (IsStorageFailure(ex)) { return Results.Problem("دسترسی به تنظیمات امن هوش مصنوعی ممکن نیست؛ حساب سرویس و دسترسی پوشه را بررسی کنید.", statusCode: 503); }
        });
        group.MapPut("/", async (AiSettingsInput input, AiSettingsStore store, CancellationToken ct) => {
            try { return Results.Ok(await store.SaveAsync(input, ct)); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (Exception ex) when (IsStorageFailure(ex)) { return Results.Problem("ذخیره امن تنظیمات ممکن نیست؛ حساب سرویس و دسترسی پوشه را بررسی کنید.", statusCode: 503); }
        });
        group.MapDelete("/", async (AiSettingsStore store, CancellationToken ct) => {
            try { await store.DeleteAsync(ct); return Results.NoContent(); }
            catch (Exception ex) when (IsStorageFailure(ex)) { return Results.Problem("حذف تنظیمات ممکن نیست.", statusCode: 503); }
        });
        group.MapPost("/test", async (AiSettingsStore store, LocalEmbeddings embeddings, CancellationToken ct) => {
            try
            {
                var settings = await store.GetForAnalysisAsync(ct);
                if (settings is null) return Results.Conflict(new { error = "ابتدا تنظیمات و کلید را ذخیره کنید." });
                // Fixed host, no redirects or proxy: a user cannot redirect the key to an arbitrary endpoint.
                using var handler = new InternalModelHandler();
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                using var request = settings.Provider == "Ollama"
                    ? new HttpRequestMessage(HttpMethod.Post, (settings.LocalAddress ?? "http://127.0.0.1:11434") + "/api/show") { Content = System.Net.Http.Json.JsonContent.Create(new { model = settings.Model }) }
                    : settings.Provider == "OpenAICompatible" ? new HttpRequestMessage(HttpMethod.Get, settings.LocalAddress!.TrimEnd('/') + "/models")
                    : new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models/" + Uri.EscapeDataString(settings.Model));
                if (settings.Provider is "OpenAI" or "OpenAICompatible" && settings.ApiKey is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return Results.Json(new { success = false, error = "ارائه‌دهنده اتصال یا دسترسی به مدل را تأیید نکرد." }, statusCode: 502);
                if (settings.Provider == "OpenAICompatible") {
                    if (response.Content.Headers.ContentLength > 262144) return Results.Problem("پاسخ فهرست مدل‌ها بیش از حد بزرگ است.", statusCode: 502);
                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    using var buffer = new MemoryStream(); var bytes = new byte[4096]; int n;
                    while ((n = await stream.ReadAsync(bytes, ct)) > 0) { if (buffer.Length + n > 262144) return Results.Problem("پاسخ فهرست مدل‌ها بیش از حد بزرگ است.", statusCode: 502); buffer.Write(bytes, 0, n); }
                    using var doc = System.Text.Json.JsonDocument.Parse(buffer.ToArray());
                    if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != System.Text.Json.JsonValueKind.Array || !data.EnumerateArray().Any(x => x.TryGetProperty("id", out var id) && id.GetString() == settings.Model)) return Results.Json(new { success = false, error = "مدل تنظیم‌شده در فهرست مدل‌های سرور پیدا نشد." }, statusCode: 502);
                }
                if (settings.Provider == "Ollama") {
                    if (response.Content.Headers.ContentLength > 4194304) return Results.Problem(statusCode:502);
                    await response.Content.LoadIntoBufferAsync(4194304, ct);
                    using var model = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>(ct);
                    if (model == null || !model.RootElement.TryGetProperty("capabilities", out var features) ||
                        features.ValueKind != System.Text.Json.JsonValueKind.Array ||
                        !features.EnumerateArray().Any(f => f.GetString() == "completion"))
                        return Results.Json(new { error = "مدل انتخاب‌شده توانایی تولید متن را اعلام نکرد." }, statusCode:502);
                    if (settings.EmbeddingModel != null) {
                        var vectors = await embeddings.Encode(settings, ["آزمون دانش محصول"],ct);
                        return Results.Ok(new { success = true, dimensions = vectors[0].Length });
                    }
                }
                return Results.Ok(new { success = true });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or System.Text.Json.JsonException or InvalidOperationException || IsStorageFailure(ex))
            { return Results.Problem("آزمایش اتصال ممکن نشد؛ شبکه، کلید، مدل و تنظیمات سرویس را بررسی کنید.", statusCode: 503); }
        });
    }
    private static bool IsStorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or PlatformNotSupportedException;
}
