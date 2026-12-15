using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace EllamAPI;

public sealed record WorkspaceSettingsInput(string? Name, string? TimeZoneId, int Revision);
public sealed record BudgetSettingsInput(string? CurrencyCode, decimal? MaxCampaignBudget, int MaxSandboxRecipients, bool SandboxCampaignsEnabled, int Revision);
public sealed record GeographyOptionInput(string? Province, string? City);

public static partial class WorkspaceSettingsEndpoints
{
    public static void MapWorkspaceSettingsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/settings").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/geography", async (EllamDbContext db, CancellationToken ct) => Results.Ok(await db.WorkspaceGeographyOptions.AsNoTracking().OrderBy(x => x.Province).ThenBy(x => x.City).Select(x => new { x.Id, x.Province, x.City, x.UpdatedAt }).ToListAsync(ct)));
        group.MapPost("/geography", async (GeographyOptionInput input, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidGeography(input)) return Results.BadRequest(new { error = "استان الزامی است و شهر باید از فهرست استان‌های تعریف‌شده باشد." });
            var province = input.Province!.Trim(); var city = input.City?.Trim() ?? "";
            if (city != "" && !await db.WorkspaceGeographyOptions.AnyAsync(x => x.Province == province && x.City == "", ct)) return Results.BadRequest(new { error = "ابتدا استان را در فهرست ثبت کنید." });
            if (await db.WorkspaceGeographyOptions.AnyAsync(x => x.Province == province && x.City == city, ct)) return Results.Conflict(new { error = "این استان یا شهر قبلاً ثبت شده است." });
            var row = new WorkspaceGeographyOption { Province = province, City = city };
            db.WorkspaceGeographyOptions.Add(row);
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { return Results.Conflict(new { error = "این گزینه هم‌زمان ثبت شده است." }); }
            return Results.Ok(new { row.Id, row.Province, row.City, row.UpdatedAt });
        });
        group.MapPut("/geography/{id:guid}", async (Guid id, GeographyOptionInput input, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidGeography(input)) return Results.BadRequest(new { error = "استان الزامی است و نام شهر معتبر نیست." });
            var row = await db.WorkspaceGeographyOptions.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            var province = input.Province!.Trim(); var city = input.City?.Trim() ?? "";
            if (city != "" && !await db.WorkspaceGeographyOptions.AnyAsync(x => x.Province == province && x.City == "" && x.Id != id, ct)) return Results.BadRequest(new { error = "ابتدا استان را در فهرست ثبت کنید." });
            if (await db.WorkspaceGeographyOptions.AnyAsync(x => x.Id != id && x.Province == province && x.City == city, ct)) return Results.Conflict(new { error = "این استان یا شهر قبلاً ثبت شده است." });
            var used = row.City == "" ? await db.CustomerSegments.AnyAsync(x => x.ProvincesJson.Contains($"\"{row.Province}\"") || x.Province == row.Province, ct) || await db.WorkspaceGeographyOptions.AnyAsync(x => x.Province == row.Province && x.City != "", ct) : await db.CustomerSegments.AnyAsync(x => x.CitiesJson.Contains($"\"{row.City}\"") || x.City == row.City, ct);
            if (used && (row.Province != province || row.City != city)) return Results.Conflict(new { error = "این گزینه در یک بخش مشتری یا شهرهای وابسته استفاده شده است؛ ابتدا وابستگی‌ها را ویرایش کنید." });
            row.Province = province; row.City = city; row.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { return Results.Conflict(new { error = "این گزینه هم‌زمان تغییر کرده است." }); }
            return Results.Ok(new { row.Id, row.Province, row.City, row.UpdatedAt });
        });
        group.MapDelete("/geography/{id:guid}", async (Guid id, EllamDbContext db, CancellationToken ct) =>
        {
            var row = await db.WorkspaceGeographyOptions.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            var used = row.City == "" ? await db.CustomerSegments.AnyAsync(x => x.ProvincesJson.Contains($"\"{row.Province}\"") || x.Province == row.Province, ct) || await db.WorkspaceGeographyOptions.AnyAsync(x => x.Province == row.Province && x.City != "", ct) : await db.CustomerSegments.AnyAsync(x => x.CitiesJson.Contains($"\"{row.City}\"") || x.City == row.City, ct);
            if (used) return Results.Conflict(new { error = "این گزینه در بخش مشتری یا فهرست شهرهای یک استان استفاده می‌شود." });
            db.WorkspaceGeographyOptions.Remove(row); await db.SaveChangesAsync(ct); return Results.NoContent();
        });
        group.MapGet("/workspace", async (EllamDbContext db, CancellationToken ct) => Results.Ok(View(await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new WorkspaceConfiguration())));
        group.MapPut("/workspace", async (WorkspaceSettingsInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 120 || input.Revision < 0 || !ValidTimeZone(input.TimeZoneId)) return Results.BadRequest(new { error = "نام فضای کاری، منطقه زمانی یا نسخه معتبر نیست." });
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            var row = await db.WorkspaceConfigurations.SingleOrDefaultAsync(x => x.Id == 1, ct);
            if ((row?.Revision ?? 0) != input.Revision) return Results.Conflict(new { error = "تنظیمات هم‌زمان تغییر کرده است؛ دوباره دریافت کنید." });
            if (row is null) { row = new WorkspaceConfiguration { Revision = 1 }; db.WorkspaceConfigurations.Add(row); }
            else row.Revision++;
            row.Name = input.Name.Trim(); row.TimeZoneId = input.TimeZoneId!.Trim(); row.UpdatedBy = actor; row.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "تنظیمات هم‌زمان تغییر کرده است." }); } catch (DbUpdateException) { return Results.Conflict(new { error = "تنظیمات هم‌زمان ثبت شده؛ صفحه را تازه کنید." }); }
            return Results.Ok(View(row));
        });
        group.MapGet("/budget", async (EllamDbContext db, CancellationToken ct) => Results.Ok(BudgetView(await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new WorkspaceConfiguration())));
        group.MapPut("/budget", async (BudgetSettingsInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            var currency = input.CurrencyCode?.Trim().ToUpperInvariant();
            if (!ValidCurrency().IsMatch(currency ?? "") || input.MaxCampaignBudget is < 0 or > 9999999999999999.99m || input.MaxCampaignBudget.HasValue && decimal.Round(input.MaxCampaignBudget.Value, 2) != input.MaxCampaignBudget.Value || input.MaxSandboxRecipients is < 1 or > 100 || input.Revision < 0)
                return Results.BadRequest(new { error = "واحد پول، سقف بودجه، تعداد گیرنده (۱ تا ۱۰۰) یا نسخه معتبر نیست." });
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            var row = await db.WorkspaceConfigurations.SingleOrDefaultAsync(x => x.Id == 1, ct);
            if ((row?.Revision ?? 0) != input.Revision) return Results.Conflict(new { error = "تنظیمات هم‌زمان تغییر کرده است؛ دوباره دریافت کنید." });
            if (row is null) { row = new WorkspaceConfiguration { Revision = 1 }; db.WorkspaceConfigurations.Add(row); } else row.Revision++;
            row.CurrencyCode = currency!; row.MaxCampaignBudget = input.MaxCampaignBudget; row.MaxSandboxRecipients = input.MaxSandboxRecipients; row.SandboxCampaignsEnabled = input.SandboxCampaignsEnabled; row.UpdatedBy = actor; row.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "تنظیمات هم‌زمان تغییر کرده است." }); } catch (DbUpdateException) { return Results.Conflict(new { error = "تنظیمات هم‌زمان ثبت شده؛ صفحه را تازه کنید." }); }
            return Results.Ok(BudgetView(row));
        });
        group.MapGet("/policies", () => Results.Ok(new { outboundConsentRequired = true, consentPolicyEditable = false, aiExternalTransfer = "per-operation-confirmation", messageRetentionAutomation = false, auditRetention = "preserved-by-current-policy", note = "سیاست‌های رضایت تماس و اجازه انتقال داده در مسیرهای مربوط اعمال می‌شوند؛ حذف خودکار داده/پیام فعال نیست." }));
        group.MapGet("/integrations", async (EllamDbContext db, AiSettingsStore ai, BrowserSessions sessions, CancellationToken ct) =>
        {
            var settings = await ai.GetForAnalysisAsync(ct);
            var channels = await db.CommunicationChannels.AsNoTracking().GroupBy(x => x.Status).Select(g => new { status = g.Key, count = g.Count() }).ToDictionaryAsync(x => x.status, x => x.count, ct);
            var browserSources = await db.SourceAccessSettings.AsNoTracking().Where(x => x.Mode == "BrowserSession").Select(x => new { x.SourceId, x.Revision }).ToListAsync(ct);
            return Results.Ok(new { ai = new { configured = settings is not null, provider = settings?.Provider, model = settings?.Model, hasApiKey = settings?.ApiKey is not null }, communications = new { channelCount = channels.Values.Sum(), statuses = channels, externalDeliveryEnabled = false }, browser = new { configuredSources = browserSources.Count, sessions = browserSources.Select(x => new { x.SourceId, state = sessions.Get(x.SourceId) }) }, integrationsCanSendRealMessages = false });
        });
    }
    private static object View(WorkspaceConfiguration x) => new { x.Name, x.TimeZoneId, x.Revision, x.UpdatedBy, x.UpdatedAt };
    private static object BudgetView(WorkspaceConfiguration x) => new { x.CurrencyCode, x.MaxCampaignBudget, x.MaxSandboxRecipients, x.SandboxCampaignsEnabled, x.Revision, x.UpdatedBy, x.UpdatedAt };
    private static bool ValidGeography(GeographyOptionInput input) => !string.IsNullOrWhiteSpace(input.Province) && input.Province.Trim().Length <= 100 && (input.City?.Length ?? 0) <= 100 && (input.City is null || input.City.Trim().Length > 0 || input.City.Length == 0);
    private static bool ValidTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100) return false;
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(value); return true; }
        catch (TimeZoneNotFoundException) { try { return TimeZoneInfo.TryConvertIanaIdToWindowsId(value, out var windowsId) && TimeZoneInfo.FindSystemTimeZoneById(windowsId) is not null; } catch (TimeZoneNotFoundException) { return false; } }
        catch (InvalidTimeZoneException) { return false; }
    }
    private static Regex ValidCurrency() => CurrencyRegex();
    [GeneratedRegex("^[A-Z]{3}$", RegexOptions.CultureInvariant)] private static partial Regex CurrencyRegex();
}
