using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application;
using EllamAPI.BackgroundJobs;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class BrowserSessionEndpoints
{
    public static void MapBrowserSessionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/browser-session")
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/", async (Guid sourceId, EllamDbContext db, BrowserSessions sessions, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            return Results.Ok(sessions.Get(sourceId));
        });
        group.MapPost("/start", async (Guid sourceId, EllamDbContext db, BrowserSessions sessions, DivarContinuousSession continuous, IConfiguration config, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "ابتدا دسترسی منبع را تأیید کنید." });
            if (!Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !uri.Host.Equals("divar.ir", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
                return Results.Conflict(new { error = "این روش فعلاً فقط برای منبع دیوار در دسترس است." });
            var mode = await db.SourceAccessSettings.AsNoTracking().Where(x => x.SourceId == sourceId).Select(x => x.Mode).SingleOrDefaultAsync(ct);
            if (mode != "BrowserSession") return Results.Conflict(new { error = "ابتدا روش دسترسی مرورگر را ذخیره کنید." });
            if (config.GetValue("Crawl:ContinuousDivarEnabled", false))
            {
                if (await db.CrawlSchedules.AsNoTracking().AnyAsync(x => x.SourceId == sourceId && x.Enabled && x.ContinuousEnabled, ct))
                    return Results.Conflict(new { error = "ابتدا برنامه خزش را متوقف کنید، سپس مرورگر ورود را باز کنید." });
                await continuous.ReleaseAsync(sourceId, ct);
            }
            return sessions.Start(sourceId) ? Results.Accepted(value: sessions.Get(sourceId)) : Results.Conflict(new { error = "مرورگر ورود دیگری در حال اجرا است." });
        });
        group.MapPost("/stop", async (Guid sourceId, EllamDbContext db, BrowserSessions sessions, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            await sessions.Stop(sourceId);
            return Results.Ok(sessions.Get(sourceId));
        });
        group.MapPost("/preview", async (Guid sourceId, BrowserPreviewInput input, EllamDbContext db, BrowserSessions sessions, IConfiguration config, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved || !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var origin) || origin.Scheme != "https" || !origin.Host.Equals("divar.ir", StringComparison.OrdinalIgnoreCase) || !origin.IsDefaultPort || !string.IsNullOrEmpty(origin.UserInfo))
                return Results.Conflict(new { error = "این آزمون فقط برای منبع تأییدشده دیوار قابل استفاده است." });
            var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            if (access?.Mode != "BrowserSession") return Results.Conflict(new { error = "روش دسترسی مرورگر را ذخیره کنید." });
            if (!ValidAdUrl(input.Url)) return Results.BadRequest(new { error = "نشانی کامل آگهی دیوار را بدون پارامتر یا fragment وارد کنید." });
            if (input.SaveAdvertisement && !input.RevealContact) return Results.BadRequest(new { error = "برای ثبت آگهی، درخواست نمایش شماره را فعال کنید." });
            // Separate contact budget shared across sources/processes and persisted across restart.
            // This local safety setting is not a statement of Divar's actual limits.
            var reservation = input.RevealContact ? await DivarContactThrottle.TryAcquireAsync(db, config, ct) :
                (true, await DomainRequestThrottle.TryReserveAsync(db, "divar.ir", TimeSpan.FromSeconds(CrawlHandler.RequestIntervalSeconds(config, "divar.ir")), ct));
            var remaining = reservation.Item2;
            if (!reservation.Item1 || remaining > TimeSpan.Zero)
            {
                context.Response.Headers.RetryAfter = Math.Ceiling(remaining.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Json(new { error = "برای رعایت فاصله درخواست‌ها کمی صبر کنید و دوباره تلاش کنید." }, statusCode: 429);
            }
            if (input.RevealContact)
            {
                var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
                // Record the explicit action before contacting the source; never record URL, phone or credentials.
                db.AccountAuditEvents.Add(new AccountAuditEvent { ActorId = actor, TargetUserId = actor, Action = "BrowserContactPreview", Detail = sourceId.ToString("D") });
                await db.SaveChangesAsync(ct);
            }
            BrowserPreviewResult? preview;
            try { preview = await sessions.Preview(sourceId, input.Url!, input.RevealContact, ct); }
            catch (BrowserPreviewFailure failure)
            {
                if (failure.Code is "BROWSER_RATE_LIMITED" or "BROWSER_ACCESS_DENIED" or "BROWSER_AUTH_REQUIRED" or "BROWSER_ACCESS_CHALLENGE" or "BROWSER_REQUEST_BUDGET_EXHAUSTED" or "BROWSER_BUDGET_CLOCK_ROLLBACK" or "BROWSER_BUDGET_STORAGE_FAILED")
                {
                    await DomainRequestThrottle.DeferAsync(db, "divar.ir", TimeSpan.FromHours(1), ct);
                    await DivarContactThrottle.DeferAsync(db, ct);
                }
                var message = failure.Code switch {
                    "BROWSER_RATE_LIMITED" => "دیوار محدودیت تعداد درخواست اعلام کرد؛ عملیات متوقف شد.",
                    "BROWSER_ACCESS_DENIED" => "دیوار دسترسی را رد کرد؛ پیش از ادامه وضعیت حساب را بررسی کنید.",
                    "BROWSER_AUTH_REQUIRED" => "نشست دیوار نیاز به ورود مجدد دارد.",
                    "BROWSER_ACCESS_CHALLENGE" => "دیوار بررسی امنیتی درخواست کرده است؛ عملیات متوقف شد.",
                    "BROWSER_REQUEST_BUDGET_EXHAUSTED" => "سقف درخواست‌های این مشاهده پر شد؛ عملیات متوقف شد.",
                    "BROWSER_SHARED_BUDGET_EXHAUSTED" => "سقف مشترک درخواست‌های مرورگر پر شد؛ عملیات متوقف شد.",
                    "BROWSER_BUDGET_CLOCK_ROLLBACK" => "ساعت سیستم عقب رفته است؛ بررسی ساعت سرور لازم است.",
                    "BROWSER_BUDGET_STORAGE_FAILED" => "ذخیره محدودیت درخواست در پروفایل مرورگر ممکن نشد؛ عملیات متوقف شد.",
                    _ => "دریافت آگهی ممکن نشد."
                };
                return Results.Json(new { error = message, errorCode = failure.Code }, statusCode: failure.Code == "BROWSER_RATE_LIMITED" ? 429 : 409);
            }
            if (preview?.ContactResult?.ErrorCode is "CONTACT_RATE_LIMITED" or "CONTACT_ACCESS_DENIED")
                await DivarContactThrottle.DeferAsync(db, ct);
            // A configuration change while browsing revokes the in-flight response.
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId && x.Revision == source.Revision && x.Status == SourceReviewStatus.Approved, ct) ||
                !await db.SourceAccessSettings.AsNoTracking().AnyAsync(x => x.SourceId == sourceId && x.Revision == access.Revision && x.Mode == "BrowserSession", ct))
                return Results.Conflict(new { error = "تنظیمات منبع هنگام آزمون تغییر کرد؛ دوباره تلاش کنید." });
            if (preview is null) return Results.Conflict(new { error = "دریافت آگهی ممکن نشد؛ مرورگر ورود را ببندید و تنظیمات و نشست را بررسی کنید." });
            DivarAdvertisementResult? saved = null;
            AdvertisementPartyKind? party = null;
            if (input.SaveAdvertisement)
            {
                var observation = new DivarAdvertisementObservation(sourceId, source.Revision, access.Revision,
                    preview.Observation.SourceUrl, preview.Observation.Title, null, preview.ContactState,
                    preview.ContactResult?.Phones ?? [], preview.CategoryPath);
                // Only a validated explicit personal classification from this
                // same preview is converted to linker evidence; all other
                // cases require review and never invent a business name.
                AdvertisementPartyEvidence? evidence = preview.Advertiser is { Kind: "person", Reason: "explicit_advertiser_type" } &&
                    preview.Advertiser.Evidence.SequenceEqual(new[] { "explicit_person_type" })
                    ? new("advertiser_type", "شخصی", null, null) : null;
                if (preview.ProfessionalProfile is { BusinessName: not null } profile && preview.Advertiser.Kind != "person" && preview.Advertiser.Reason != "conflicting_evidence")
                    evidence = new("divar_pro_profile", profile.ProfileUrl, "advertiser_name", profile.BusinessName,
                        preview.Location?.Address, preview.Location?.Latitude, preview.Location?.Longitude);
                else if (preview.ProfessionalProfile is not null && preview.Advertiser.Kind == "person")
                    evidence = null;
                (saved, party) = await new DivarPreviewImporter(db).ImportAsync(observation, evidence, ct);
            }
            return Results.Ok(new { authStatus = "unknown", message = input.SaveAdvertisement ? "نتیجه ثبت را بررسی کنید؛ اعتبار ورود به‌طور مستقل تأیید نشده است." : "این آزمون ورود را تأیید نمی‌کند و نتیجه ذخیره نمی‌شود.", observation = preview.Observation, contactResult = preview.ContactResult, categoryPath = preview.CategoryPath, advertiser = preview.Advertiser, professionalProfile = preview.ProfessionalProfile, location = preview.Location, saveDisposition = saved?.Disposition.ToString(), partyDisposition = party?.ToString() });
        });
    }

    private static bool ValidAdUrl(string? value) => value is { Length: > 0 and <= 1000 } &&
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.Host.Equals("divar.ir", StringComparison.OrdinalIgnoreCase) && url.IsDefaultPort &&
        string.IsNullOrEmpty(url.UserInfo) && string.IsNullOrEmpty(url.Query) && string.IsNullOrEmpty(url.Fragment) &&
        Regex.IsMatch(url.AbsolutePath, @"\A/v/[^/]+/[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}

public sealed record BrowserSessionView(string Status, string Message, DateTimeOffset? StartedAt);
public sealed record BrowserPreviewInput(string? Url, bool RevealContact = false, bool SaveAdvertisement = false);
public sealed record BrowserPreviewObservation(string SourceUrl, string Title, string[] Phones);
public sealed record BrowserContactResult(string Status, string[]? Phones, string? ErrorCode);
public sealed record BrowserAdvertiser(string Kind, string Reason, IReadOnlyList<string> Evidence);
public sealed record BrowserProfessionalProfile(string ProfileUrl, string? BusinessName);
public sealed record BrowserAdLocation(string? LocationText, string? Address, double? Latitude, double? Longitude);
public sealed record BrowserPreviewResult(BrowserPreviewObservation Observation, BrowserContactResult? ContactResult, IReadOnlyList<DivarCategoryEvidence> CategoryPath, string ContactState, BrowserAdvertiser Advertiser, BrowserProfessionalProfile? ProfessionalProfile, BrowserAdLocation? Location);
public sealed class BrowserPreviewFailure(string code) : Exception("Browser preview stopped") { public string Code { get; } = code; }

// Process state contains no site credentials; browser profiles are owned by the Python agent.
public sealed class BrowserSessions(IConfiguration config, IWebHostEnvironment environment, ILogger<BrowserSessions> logger) : IDisposable
{
    private readonly object gate = new();
    private Guid? active;
    private Process? process;
    private readonly SemaphoreSlim previewGate = new(1, 1);
    private readonly Dictionary<Guid, BrowserSessionView> views = new();
    private static readonly BrowserSessionView Closed = new("closed", "مرورگر ورود باز نیست؛ ورود و امکان خزش تأیید نشده است.", null);
    public BrowserSessionView Get(Guid id) { lock (gate) return views.GetValueOrDefault(id, Closed); }

    public bool Start(Guid id)
    {
        lock (gate)
        {
            if (active is not null) return false;
            var startedAt = DateTimeOffset.UtcNow;
            views[id] = new("opening", "در حال باز کردن مرورگر روی دسکتاپ سرور ویندوز.", startedAt);
            active = id;
            try
            {
                var agentsDirectory = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "agents"));
                var browserPython = Path.Combine(agentsDirectory, ".venv-browser", "Scripts", "python.exe");
                var executable = config["Agent:BrowserPythonExecutable"] ?? (File.Exists(browserPython) ? browserPython : config["Agent:PythonExecutable"] ?? "py");
                var info = new ProcessStartInfo(executable) {
                    WorkingDirectory = agentsDirectory,
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                info.Environment["PYTHONIOENCODING"] = "utf-8";
                info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
                // Keep the isolated browser installation independent of the service account's profile.
                info.Environment["PLAYWRIGHT_BROWSERS_PATH"] = config["Agent:BrowserBinariesPath"]
                    ?? Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH")
                    ?? Path.Combine(agentsDirectory, ".playwright-browsers");
                if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add("-3");
                foreach (var argument in new[] { "-m", "ellam_agents.browser_session", "login", "--source-id", id.ToString("D"), "--origin", "https://divar.ir" }) info.ArgumentList.Add(argument);
                process = Process.Start(info) ?? throw new InvalidOperationException();
                _ = Observe(id, process, startedAt);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                active = null; process = null;
                views[id] = new("failed", "اجرای عامل مرورگر ممکن نشد؛ نصب Python و دسترسی عامل را بررسی کنید.", startedAt);
            }
            return true;
        }
    }

    private async Task Observe(Guid id, Process child, DateTimeOffset startedAt)
    {
        // Drain stderr, but never log it: the browser might emit sensitive diagnostics.
        var drain = Drain(child.StandardError);
        try
        {
            while (await child.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length > 1024) continue;
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var state = json.RootElement.GetProperty("status").GetString();
                    lock (gate)
                    {
                        if (state == "open") views[id] = new("open", "پنجره مرورگر باز است؛ ورود را در همان پنجره انجام دهید. ورود هنوز تأیید نشده است.", startedAt);
                        else if (state == "failed") {
                            var code = json.RootElement.TryGetProperty("error_code", out var error) ? error.GetString() : null;
                            var message = code switch {
                                "INTERACTIVE_DESKTOP_REQUIRED" => "برنامه باید در نشست دسکتاپ ویندوز اجرا شود؛ سرویس بدون دسکتاپ نمی‌تواند پنجره ورود را نمایش دهد.",
                                "PLAYWRIGHT_NOT_INSTALLED" => "بسته Playwright در Python عامل نصب نشده است.",
                                "PROFILE_IN_USE" => "نشست این منبع در فرآیند دیگری باز است.",
                                "PROFILE_SECURITY_FAILED" => "ایجاد فضای خصوصی نشست مرورگر ممکن نشد.",
                                _ => "مرورگر باز نشد؛ نصب مرورگر و دسترسی شبکه و اجرای برنامه در دسکتاپ ویندوز را بررسی کنید."
                            };
                            views[id] = new("failed", message, startedAt);
                        }
                        else if (state == "closed") views[id] = Closed;
                    }
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
            }
            await child.WaitForExitAsync();
            await drain;
            lock (gate) if (views.GetValueOrDefault(id)?.Status is "opening" or "open") views[id] = child.ExitCode == 0 ? Closed : new("failed", "عامل مرورگر به‌طور غیرمنتظره پایان یافت.", startedAt);
        }
        finally
        {
            lock (gate) { if (ReferenceEquals(process, child)) { active = null; process = null; } }
            child.Dispose();
        }
    }

    private static async Task Drain(StreamReader stream)
    {
        var buffer = new char[4096];
        while (await stream.ReadAsync(buffer) != 0) { }
    }

    public async Task<BrowserPreviewResult?> Preview(Guid id, string url, bool revealContact, CancellationToken ct)
    {
        var agentsDirectory = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "agents"));
        var browserPython = Path.Combine(agentsDirectory, ".venv-browser", "Scripts", "python.exe");
        var executable = config["Agent:BrowserPythonExecutable"] ?? (File.Exists(browserPython) ? browserPython : config["Agent:PythonExecutable"] ?? "py");
        var info = new ProcessStartInfo(executable) {
            WorkingDirectory = agentsDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        info.Environment["PLAYWRIGHT_BROWSERS_PATH"] = config["Agent:BrowserBinariesPath"] ?? Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH") ?? Path.Combine(agentsDirectory, ".playwright-browsers");
        if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add("-3");
        foreach (var argument in new[] { "-m", "ellam_agents.browser_session", "fetch", "--source-id", id.ToString("D"), "--origin", "https://divar.ir", "--url", url }) info.ArgumentList.Add(argument);
        if (revealContact) info.ArgumentList.Add("--reveal-contact");
        if (!await previewGate.WaitAsync(0, ct)) throw new BrowserPreviewFailure("PROFILE_IN_USE");
        Process? child = null;
        try
        {
            child = Process.Start(info);
            if (child is null) return null;
            child.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(150));
            var outputTask = ReadLimited(child.StandardOutput, 256 * 1024, timeout.Token);
            var drain = Drain(child.StandardError);
            await child.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            await drain;
            using var json = JsonDocument.Parse(output);
            var root = json.RootElement;
            if (root.TryGetProperty("contact_timings", out var timings) && timings.ValueKind == JsonValueKind.Object)
            {
                static int? Milliseconds(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var ms) && ms is >= 0 and <= 150000 ? ms : null;
                logger.LogInformation("Divar browser timing: navigation={NavigationMs}ms control={ControlMs}ms response={ResponseMs}ms", Milliseconds(timings, "navigation_ms"), Milliseconds(timings, "control_ms"), Milliseconds(timings, "response_ms"));
            }
            if (child.ExitCode != 0)
            {
                if (SafeFailureCode(root) is { } code) throw new BrowserPreviewFailure(code);
                return null;
            }
            return ParsePreview(root, url, revealContact);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or KeyNotFoundException or System.ComponentModel.Win32Exception) { return null; }
        finally
        {
            if (child is not null)
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                child.Dispose();
            }
            previewGate.Release();
        }
    }

    public static BrowserPreviewResult? ParsePreview(JsonElement root, string url, bool revealContact)
    {
        try
        {
            if (root.GetProperty("status").GetString() != "completed" || root.GetProperty("auth_status").GetString() != "unknown" || root.GetProperty("http_status").GetInt32() != 200) return null;
            var observation = root.GetProperty("observation");
            var sourceUrl = observation.GetProperty("source_url").GetString();
            var title = observation.GetProperty("title").GetString();
            var phones = observation.GetProperty("phones");
            if (sourceUrl != url || title is null || title.Length > 1000 || phones.ValueKind != JsonValueKind.Array || phones.GetArrayLength() > 25) return null;
            var list = new List<string>();
            foreach (var phone in phones.EnumerateArray())
            {
                if (phone.ValueKind != JsonValueKind.String || phone.GetString() is not { Length: > 0 and <= 50 } value) return null;
                list.Add(value);
            }
            BrowserContactResult? contactResult = null;
            if (revealContact)
            {
                var contact = root.GetProperty("contact_result");
                var status = contact.GetProperty("status").GetString();
                if (status == "completed")
                {
                    var numbers = contact.GetProperty("phones");
                    if (numbers.ValueKind != JsonValueKind.Array || numbers.GetArrayLength() > 100) return null;
                    var contacts = new List<string>();
                    foreach (var number in numbers.EnumerateArray())
                    {
                        if (number.ValueKind != JsonValueKind.String || number.GetString() is not { Length: > 0 and <= 50 } value || !Regex.IsMatch(value, @"\A\+?[0-9]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return null;
                        contacts.Add(value);
                    }
                    contactResult = new("completed", contacts.ToArray(), null);
                }
                else if (status == "failed")
                {
                    var code = contact.GetProperty("error_code").GetString();
                    if (code is not ("CONTACT_CONTROL_NOT_FOUND" or "CONTACT_CONTROL_AMBIGUOUS" or "CONTACT_ACCESS_DENIED" or "CONTACT_RATE_LIMITED" or "CONTACT_HTTP_ERROR" or "CONTACT_RESPONSE_TOO_LARGE" or "CONTACT_RESPONSE_INVALID" or "CONTACT_RESPONSE_TIMEOUT" or "CONTACT_NOT_AVAILABLE")) return null;
                    contactResult = new("failed", null, code);
                }
                else return null;
            }
            var categoryPath = new List<DivarCategoryEvidence>();
            if (root.TryGetProperty("category_path", out var categories))
            {
                if (categories.ValueKind != JsonValueKind.Array || categories.GetArrayLength() > 10) return null;
                foreach (var category in categories.EnumerateArray())
                {
                    if (category.ValueKind != JsonValueKind.Object || !category.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                        !category.TryGetProperty("url", out var categoryUrl) || categoryUrl.ValueKind != JsonValueKind.String ||
                        name.GetString() is not { Length: > 0 and <= 150 } categoryName || categoryUrl.GetString() is not { Length: > 0 and <= 1000 } categoryLink) return null;
                    categoryPath.Add(new(categoryName, categoryLink));
                }
            }
            var contactState = root.TryGetProperty("contact_state", out var state) && state.ValueKind == JsonValueKind.String ? state.GetString() : "unavailable";
            if (contactState is not ("phone" or "chat_only" or "unavailable")) return null;
            if (!TryReadAdvertiser(root, out var advertiser)) return null;
            if (!TryReadProfileAndLocation(root, out var profile, out var location)) return null;
            return new BrowserPreviewResult(new(sourceUrl, title, list.ToArray()), contactResult, categoryPath, contactState, advertiser!, profile, location);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or KeyNotFoundException or FormatException) { return null; }
    }

    public static bool TryReadProfileAndLocation(JsonElement root, out BrowserProfessionalProfile? profile, out BrowserAdLocation? location)
    {
        profile = null; location = null;
        if (root.TryGetProperty("professional_profile", out var p))
        {
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String) return false;
            if (kind.GetString() == "business")
            {
                if (!p.TryGetProperty("reason", out var reason) || reason.GetString() != "attached_professional_profile" ||
                    !p.TryGetProperty("profile_url", out var url) || url.ValueKind != JsonValueKind.String ||
                    !AdvertisementPartyEvidencePolicy.IsValidProUrl(url.GetString()) ||
                    !p.TryGetProperty("business_name", out var name) || name.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return false;
                var nameValue = name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                if (nameValue is { Length: > 150 } || nameValue?.Any(char.IsControl) == true) return false;
                profile = new(url.GetString()!, nameValue);
            }
            else if (kind.GetString() != "unknown") return false;
        }
        if (root.TryGetProperty("location", out var l))
        {
            if (l.ValueKind != JsonValueKind.Object) return false;
            if (!ReadNullableText(l, "location_text", 300, out var text) || !ReadNullableText(l, "address", 500, out var address) ||
                !ReadNullableNumber(l, "latitude", out var lat) || !ReadNullableNumber(l, "longitude", out var lon) ||
                (lat.HasValue != lon.HasValue) || (lat.HasValue && (!double.IsFinite(lat.Value) || lat.Value is < -90 or > 90 || !double.IsFinite(lon!.Value) || lon.Value is < -180 or > 180))) return false;
            location = new(text, address, lat, lon);
        }
        return true;
    }

    private static bool ReadNullableText(JsonElement obj, string key, int max, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null) return true;
        if (item.ValueKind != JsonValueKind.String) return false;
        value = item.GetString();
        return value is null || (value.Length <= max && !value.Any(char.IsControl));
    }

    private static bool ReadNullableNumber(JsonElement obj, string key, out double? value)
    {
        value = null;
        if (!obj.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null) return true;
        if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var number)) return false;
        value = number; return true;
    }

    public static string? SafeFailureCode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "failed" ||
            !root.TryGetProperty("error_code", out var code) || code.ValueKind != JsonValueKind.String) return null;
        var value = code.GetString();
        return value is "PROFILE_IN_USE" or "SESSION_PROFILE_NOT_FOUND" or "BROWSER_FETCH_FAILED" or "BROWSER_AUTH_REQUIRED" or "BROWSER_ACCESS_DENIED" or "BROWSER_RATE_LIMITED" or "BROWSER_ACCESS_CHALLENGE" or "BROWSER_REQUEST_BUDGET_EXHAUSTED" or "BROWSER_SHARED_BUDGET_EXHAUSTED" or "BROWSER_BUDGET_CLOCK_ROLLBACK" or "BROWSER_BUDGET_STORAGE_FAILED" ? value : null;
    }

    public static bool TryReadAdvertiser(JsonElement root, out BrowserAdvertiser? result)
    {
        result = null;
        if (!root.TryGetProperty("advertiser", out var value) || value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("kind", out var kindElement) || kindElement.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("reason", out var reasonElement) || reasonElement.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("evidence", out var evidenceElement) || evidenceElement.ValueKind != JsonValueKind.Array) return false;
        var kind = kindElement.GetString();
        var reason = reasonElement.GetString();
        var evidence = new List<string>();
        foreach (var item in evidenceElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } code || evidence.Count >= 2) return false;
            evidence.Add(code);
        }
        var valid = (kind, reason) switch
        {
            ("person", "explicit_advertiser_type") => evidence.SequenceEqual(new[] { "explicit_person_type" }),
            ("business", "explicit_advertiser_type") => evidence.SequenceEqual(new[] { "explicit_business_type" }),
            ("unknown", "conflicting_evidence") => evidence.SequenceEqual(new[] { "explicit_person_type", "explicit_business_type" }),
            ("unknown", "invalid_fields" or "too_many_fields" or "no_explicit_evidence") => evidence.Count == 0,
            _ => false
        };
        if (!valid) return false;
        result = new(kind!, reason!, evidence);
        return true;
    }

    private static async Task<string> ReadLimited(StreamReader reader, int maxLength, CancellationToken ct)
    {
        var text = new System.Text.StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            if (text.Length + read > maxLength) throw new InvalidOperationException("Browser response exceeded limit.");
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }

    public async Task Stop(Guid id)
    {
        Process? child;
        lock (gate) child = active == id ? process : null;
        if (child is null) return;
        try
        {
            await child.StandardInput.WriteLineAsync("close");
            await child.StandardInput.FlushAsync();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or ObjectDisposedException)
        { try { child.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { } }
    }
    public void Dispose() { Process? child; lock (gate) child = process; if (child is not null) try { child.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { } }
}
