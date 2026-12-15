using System.Data;
using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record BusinessAiPolicyInput(bool Enabled, bool AllowExternalTransfer, int Revision);

public static class BusinessAiPolicyEndpoints
{
    public static void MapBusinessAiPolicyEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/ai-automation").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/", async (Guid sourceId, EllamDbContext db, CancellationToken ct) => {
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var policy = await db.BusinessAiAutomationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            return Results.Ok(policy is null ? new { automationAvailable = true, enabled = false, provider = "", model = "", externalTransferAuthorized = false, revision = 0, updatedBy = "", updatedAt = (DateTimeOffset?)null } : new { automationAvailable = true, enabled = policy.Enabled, provider = policy.Provider, model = policy.Model, externalTransferAuthorized = policy.ExternalTransferAuthorized, revision = policy.Revision, updatedBy = policy.UpdatedBy, updatedAt = (DateTimeOffset?)policy.UpdatedAt });
        });
        group.MapPut("/", async (Guid sourceId, BusinessAiPolicyInput input, ClaimsPrincipal principal, EllamDbContext db, AiSettingsStore settingsStore, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            if (input.Revision < 0) return Results.BadRequest(new { error = "نسخه تنظیمات معتبر نیست." });
            var settings = input.Enabled ? await settingsStore.GetForAnalysisAsync(ct) : null;
            if (input.Enabled && !BusinessPageAiAnalyzer.IsProviderAllowed(settings, input.AllowExternalTransfer)) return Results.Conflict(new { error = "تنظیمات مدل یا رضایت انتقال داده معتبر نیست." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            var policy = await db.BusinessAiAutomationSettings.SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            if ((policy?.Revision ?? 0) != input.Revision) return Results.Conflict(new { error = "تنظیمات تغییر کرده است؛ دوباره دریافت کنید." });
            if (policy is null) { policy = new BusinessAiAutomationSetting { SourceId = sourceId }; db.BusinessAiAutomationSettings.Add(policy); }
            else policy.Revision++;
            policy.Enabled = input.Enabled;
            if (input.Enabled) { policy.Provider = settings!.Provider; policy.Model = settings.Model; }
            policy.ExternalTransferAuthorized = input.Enabled && policy.Provider == "OpenAI" && input.AllowExternalTransfer;
            policy.UpdatedBy = actor; policy.UpdatedAt = DateTimeOffset.UtcNow;
            db.BusinessAiAutomationEvents.Add(new BusinessAiAutomationEvent { SourceId = sourceId, Revision = policy.Revision, Enabled = policy.Enabled, Provider = policy.Provider, Model = policy.Model, ExternalTransferAuthorized = policy.ExternalTransferAuthorized, ActorId = actor, OccurredAt = policy.UpdatedAt });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { automationAvailable = true, enabled = policy.Enabled, provider = policy.Provider, model = policy.Model, externalTransferAuthorized = policy.ExternalTransferAuthorized, revision = policy.Revision, updatedBy = policy.UpdatedBy, updatedAt = policy.UpdatedAt });
        });
        app.MapGet("/api/v1/organizations/{organizationId:guid}/ai-suggestions", async (Guid organizationId, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.Organizations.AsNoTracking().AnyAsync(x => x.Id == organizationId, ct)) return Results.NotFound();
            var query = db.BusinessAiSuggestions.AsNoTracking().Where(x => x.OrganizationId == organizationId);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.ObservedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, total, page = p, pageSize = size });
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
