using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application;
namespace Infrastrcuture;

public sealed class PythonDiscoveryPreview(string executable, string workingDirectory, Func<string, int?, CancellationToken, Task>? retryPolicy = null) : IDiscoveryPreview
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public async Task<PreviewObservation> Fetch(string url, string allowedHost, CancellationToken ct) => (await FetchCore(url, allowedHost, false, false, ct)).Observation;
    public async Task<PreviewObservation> FetchForCrawl(string url, string allowedHost, CancellationToken ct) => (await FetchCore(url, allowedHost, false, true, ct)).Observation;
    public async Task<PreviewObservation> FetchForProfile(string url, string allowedHost, bool allLinks, string rulesJson, CancellationToken ct) => (await FetchCore(url, allowedHost, false, allLinks, ct, approvedProfileRules: rulesJson)).Observation;
    public async Task<PreviewObservation> FetchForAuthenticatedCrawl(string url, string allowedHost, bool allLinks, string bearerToken, string? rulesJson, CancellationToken ct)
    {
        // Match the Python HTTP adapter's bounded RFC 6750 credential syntax.
        // Never include the rejected credential in exceptions or process arguments.
        if (bearerToken is null || bearerToken.Length is < 16 or > 4096 || !Regex.IsMatch(bearerToken, @"\A[A-Za-z0-9._~+/-]+=*\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            throw new ArgumentException("Invalid bearer credential.", nameof(bearerToken));
        return (await FetchCore(url, allowedHost, false, allLinks, ct, approvedProfileRules: rulesJson, bearerToken: bearerToken)).Observation;
    }
    public Task<AiPreviewObservation> FetchForAi(string url, string allowedHost, CancellationToken ct) => FetchCore(url, allowedHost, true, false, ct);
    public async Task<StructurePreviewObservation> FetchForStructure(string url, string allowedHost, CancellationToken ct)
    {
        var result = await FetchCore(url, allowedHost, false, false, ct, true);
        using var sample = JsonDocument.Parse(result.Content);
        return new StructurePreviewObservation(result.Observation, sample.RootElement.GetProperty("html").GetString()!, sample.RootElement.GetProperty("jsonld").GetString()!);
    }
    public async Task<SitemapBatch> FetchSitemapBatch(string url, string allowedHost, int offset, string? expectedSha256, int batchSize, int maxDocumentBytes, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(35), ct)) throw new InvalidOperationException("عامل دریافت صفحه مشغول است.");
        try
        {
            if (retryPolicy != null) await retryPolicy(allowedHost, null, ct);
            var utf8 = new UTF8Encoding(false);
            var start = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8, UseShellExecute = false, CreateNoWindow = true };
            start.Environment["PYTHONIOENCODING"] = "utf-8"; start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add("-3");
            start.ArgumentList.Add("-m"); start.ArgumentList.Add("ellam_agents");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ابزار جمع‌آوری در دسترس نیست.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var output = ReadBoundedAsync(process.StandardOutput, process, 8 * 1024 * 1024, timeout.Token);
                var error = ReadBoundedAsync(process.StandardError, process, 64 * 1024, timeout.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { mode = "sitemap_batch", source_url = url, allowed_host = allowedHost, approved = true, offset, expected_sha256 = expectedSha256, batch_size = batchSize, max_document_bytes = maxDocumentBytes }).AsMemory(), timeout.Token);
                process.StandardInput.Close(); await process.WaitForExitAsync(timeout.Token);
                var json = await output; var diagnostics = await error;
                if (process.ExitCode != 0)
                {
                    if (await ApplyRetryAsync(allowedHost, diagnostics, ct) is int blocked)
                        throw new DiscoveryPreviewException($"SITEMAP_HTTP_{blocked}", blocked);
                    string message;
                    try { using var document = JsonDocument.Parse(diagnostics); message = document.RootElement.GetProperty("error").GetString() ?? ""; }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { message = ""; }
                    if (message.StartsWith("Sitemap request failed (", StringComparison.Ordinal) && message.EndsWith(')') && int.TryParse(message.AsSpan("Sitemap request failed (".Length, message.Length - "Sitemap request failed (".Length - 1), out var status) && status is >= 100 and <= 599)
                        throw new DiscoveryPreviewException($"SITEMAP_HTTP_{status}");
                    throw new DiscoveryPreviewException("SITEMAP_INVALID_OR_UNAVAILABLE");
                }
                var batch = JsonSerializer.Deserialize<SitemapBatch>(json, JsonOptions);
                if (batch is null || batch.Kind is not ("sitemapindex" or "urlset") || batch.Urls is null || batch.Urls.Length > batchSize || batch.Sha256 is not { Length: 64 } || batch.NextOffset is int next && next <= offset) throw new InvalidOperationException("پاسخ نقشه سایت معتبر نیست.");
                return batch;
            }
            catch (OperationCanceledException) { KillIfRunning(process); if (ct.IsCancellationRequested) throw; throw new InvalidOperationException("زمان دریافت نقشه سایت به پایان رسید."); }
            catch { KillIfRunning(process); throw; }
        }
        finally { Gate.Release(); }
    }
    public Task<AiPreviewObservation> ExtractStored(string url, string html, bool structure, string? rules, bool allLinks, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(html);
        return FetchCore(url, "", false, allLinks, ct, structure, rules, storedHtml: html);
    }

    private async Task<AiPreviewObservation> FetchCore(string url, string allowedHost, bool includeAiContent, bool includeAllLinks, CancellationToken ct, bool includeStructure = false, string? approvedProfileRules = null, string? bearerToken = null, string? storedHtml = null)
    {
        // Bound subprocesses globally while permitting multiple sources to progress.
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(35), ct)) throw new InvalidOperationException("عامل دریافت صفحه مشغول است؛ کمی بعد دوباره تلاش کنید.");
        try
        {
            if (retryPolicy != null) await retryPolicy(allowedHost, null, ct);
            var utf8 = new UTF8Encoding(false);
            var start = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8, UseShellExecute = false, CreateNoWindow = true };
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add("-3");
            start.ArgumentList.Add("-m"); start.ArgumentList.Add("ellam_agents");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ابزار جمع‌آوری در دسترس نیست.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var output = ReadBoundedAsync(process.StandardOutput, process, 8 * 1024 * 1024, timeout.Token);
                var error = ReadBoundedAsync(process.StandardError, process, 64 * 1024, timeout.Token);
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { mode = storedHtml is null ? "fetch" : "extract", html = storedHtml, offline_links = storedHtml != null, save_public_snapshot = storedHtml == null && bearerToken == null, source_url = url, allowed_host = allowedHost, approved = storedHtml == null, include_ai_content = includeAiContent, include_all_links = includeAllLinks, include_structure_sample = includeStructure, approved_profile_rules = approvedProfileRules, bearer_token = bearerToken }).AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                var json = await output; var diagnostics = await error;
                if (process.ExitCode != 0)
                {
                    if (await ApplyRetryAsync(allowedHost, diagnostics, ct) is int blocked)
                        throw new DiscoveryPreviewException(ExplainFailure(diagnostics), blocked, "SOURCE_RETRY_AFTER");
                    throw new DiscoveryPreviewException(ExplainFailure(diagnostics), ExtractHttpStatus(diagnostics), ExtractFailureCode(diagnostics));
                }
                PreviewObservation? observation;
                try { observation = JsonSerializer.Deserialize<PreviewObservation>(json, JsonOptions); }
                catch (JsonException ex) { throw new InvalidOperationException("پاسخ ابزار جمع‌آوری معتبر نیست.", ex); }
                if (observation is null || observation.SourceUrl != url || observation.Title is null || observation.Phones is null ||
                    observation.ContactPermission != "unknown" || observation.StoragePermission != "requires_policy_check")
                    throw new InvalidOperationException("قرارداد پاسخ ابزار جمع‌آوری معتبر نیست.");
                if (storedHtml == null && bearerToken == null) {
                    using var data = JsonDocument.Parse(json);
                    if (data.RootElement.TryGetProperty("public_snapshot", out var snapshot))
                        observation = observation with { PublicSnapshot = snapshot.GetString() };
                }
                var content = "";
                if (includeAiContent) {
                    using var document = JsonDocument.Parse(json);
                    if (!document.RootElement.TryGetProperty("ai_content", out var contentElement) || contentElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content = contentElement.GetString()) || content.Length > 24000)
                        throw new InvalidOperationException("متن صفحه برای تحلیل در دسترس نیست یا بیش از اندازه مجاز است.");
                }
                if (includeStructure) {
                    using var document = JsonDocument.Parse(json);
                    if (!document.RootElement.TryGetProperty("structure_sample", out var html) || html.ValueKind != JsonValueKind.String ||
                        !document.RootElement.TryGetProperty("jsonld_structure_sample", out var jsonld) || jsonld.ValueKind != JsonValueKind.String ||
                        (html.GetString()?.Length ?? 0) > 16000 || (jsonld.GetString()?.Length ?? 0) > 16000)
                        throw new InvalidOperationException("نمونه ساختار صفحه معتبر نیست.");
                    content = JsonSerializer.Serialize(new { html = html.GetString(), jsonld = jsonld.GetString() });
                }
                return new AiPreviewObservation(observation, content);
            }
            catch (OperationCanceledException) { KillIfRunning(process); if (ct.IsCancellationRequested) throw; throw new DiscoveryPreviewException("زمان دریافت منبع به پایان رسید.", failureCode: "SOURCE_FETCH_TIMEOUT"); }
            catch { KillIfRunning(process); throw; }
        }
        finally { Gate.Release(); }
    }

    private static string ExtractFailureCode(string diagnostics)
    {
        // Never persist the diagnostics: they originate in another process and may
        // contain URLs, credentials or other sensitive values. Only allowlisted
        // constant codes leave this boundary.
        try
        {
            using var json = JsonDocument.Parse(diagnostics);
            var error = json.RootElement.GetProperty("error").GetString();
            return error switch {
                "Source DNS lookup failed" => "SOURCE_FETCH_DNS",
                "Secure source request failed" => "SOURCE_FETCH_NETWORK",
                "Only HTML content is accepted" => "SOURCE_FETCH_NON_HTML",
                "Response exceeds the size limit" => "SOURCE_FETCH_TOO_LARGE",
                "Unsupported HTML character encoding" or "Invalid HTML character encoding" => "SOURCE_FETCH_ENCODING",
                "Private, reserved or unresolved addresses are not allowed" => "SOURCE_FETCH_UNSAFE_ADDRESS",
                _ => "SOURCE_ACCESS_FETCH_FAILED"
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return "SOURCE_ACCESS_FETCH_FAILED"; }
    }

    private async Task<int?> ApplyRetryAsync(string host, string diagnostics, CancellationToken ct)
    {
        var status = ExtractHttpStatus(diagnostics);
        if (status is not (429 or 503)) return null;
        var seconds = status == 429 ? 3600 : 0;
        using var document = JsonDocument.Parse(diagnostics);
        if (document.RootElement.TryGetProperty("retry_seconds", out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int delay) && delay is > 0 and <= 31536000)
            seconds = delay;
        if (seconds == 0) return null;
        if (retryPolicy != null) await retryPolicy(host, seconds, ct);
        return status;
    }

    private static int? ExtractHttpStatus(string diagnostics)
    {
        try
        {
            using var json = JsonDocument.Parse(diagnostics);
            var error = json.RootElement.GetProperty("error").GetString() ?? "";
            const string prefix = "Source did not return a usable page (";
            if (error.StartsWith(prefix, StringComparison.Ordinal) && error.EndsWith(')') && int.TryParse(error.AsSpan(prefix.Length, error.Length - prefix.Length - 1), out var status) && status is >= 100 and <= 599) return status;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
        return null;
    }

    private static string ExplainFailure(string diagnostics)
    {
        try {
            using var json = JsonDocument.Parse(diagnostics);
            var error = json.RootElement.GetProperty("error").GetString() ?? "";
            if (error.StartsWith("Source did not return a usable page (", StringComparison.Ordinal) && error.EndsWith(')') && int.TryParse(error.AsSpan("Source did not return a usable page (".Length, error.Length - "Source did not return a usable page (".Length - 1), out var status) && status is >= 100 and <= 599)
                return status is >= 300 and < 400 ? $"سایت تغییر مسیر ({status}) اعلام کرد؛ نشانی نهایی را بررسی و به‌عنوان منبع ثبت کنید." : $"سایت صفحه را با وضعیت HTTP {status} برگرداند؛ نشانی و دسترسی صفحه را بررسی کنید.";
            return error switch {
                "Source DNS lookup failed" => "نام دامنه پیدا نشد؛ نشانی و اتصال DNS سرور را بررسی کنید.",
                "Secure source request failed" => "ارتباط امن با سایت برقرار نشد؛ شبکه، گواهی و دسترسی سرور را بررسی کنید.",
                "Only HTML content is accepted" => "پاسخ سایت صفحه HTML نیست.",
                "Response exceeds the size limit" => "حجم پاسخ صفحه از حد مجاز بیشتر است.",
                "Unsupported HTML character encoding" or "Invalid HTML character encoding" => "رمزگذاری متن صفحه پشتیبانی نمی‌شود یا معتبر نیست.",
                "Private, reserved or unresolved addresses are not allowed" => "نشانی سایت به مقصد عمومی معتبر اشاره نمی‌کند.",
                _ => "دریافت صفحه ناموفق بود؛ نشانی و دسترسی منبع را بررسی کنید."
            };
        } catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return "اجرای عامل دریافت صفحه ناموفق بود؛ تنظیمات Python و دسترسی سرویس را بررسی کنید."; }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, Process process, int limit, CancellationToken ct)
    {
        var value = new StringBuilder();
        var buffer = new char[4096];
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (count == 0) return value.ToString();
            if (value.Length + count > limit)
            {
                // Terminate promptly: otherwise the child can block on a full pipe
                // while the caller is waiting for process exit.
                KillIfRunning(process);
                throw new InvalidOperationException("پاسخ ابزار جمع‌آوری از اندازه مجاز بیشتر است.");
            }
            value.Append(buffer, 0, count);
        }
    }

    private static void KillIfRunning(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* The child already exited. */ }
    }
}
