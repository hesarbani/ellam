using System.Data;
using System.Security.Claims;
using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;
public sealed record SiteStructurePolicyInput(bool Enabled, bool AllowExternalTransfer, int Revision);
public static class SiteStructureEndpoints
{
    public static string ActivationCode(WebsiteProfileVersion profile, int sourceRevision, IReadOnlySet<string> activeScopes)
        => profile.SourceRevision != sourceRevision ? "STALE_SOURCE_REVISION" : profile.IsActive ? "ACTIVE" :
            WebsiteProfileRules.IsValid(profile.RulesJson) && activeScopes.Contains(WebsiteProfileScope.Key(profile.RulesJson)) ? "ACTIVE_PROFILE_EXISTS" : "AWAITING_REVIEW";
    public static void MapSiteStructureEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/structure-ai-policy", async (Guid sourceId, EllamDbContext db, CancellationToken ct) => {
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var p = await db.Set<SiteStructurePolicy>().AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            return Results.Ok(p is null ? new { enabled = false, provider = "", model = "", externalTransferAuthorized = false, revision = 0, updatedBy = "", updatedAt = (DateTimeOffset?)null } : new { enabled = p.Enabled, provider = p.Provider, model = p.Model, externalTransferAuthorized = p.ExternalTransferAuthorized, revision = p.Revision, updatedBy = p.UpdatedBy, updatedAt = (DateTimeOffset?)p.UpdatedAt });
        });
        group.MapPut("/structure-ai-policy", async (Guid sourceId, SiteStructurePolicyInput input, ClaimsPrincipal principal, EllamDbContext db, AiSettingsStore settingsStore, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor) || actor.Length > 450) return Results.Unauthorized();
            if (input.Revision < 0) return Results.BadRequest();
            var settings = input.Enabled ? await settingsStore.GetForAnalysisAsync(ct) : null;
            if (input.Enabled && !BusinessPageAiAnalyzer.IsProviderAllowed(settings, input.AllowExternalTransfer)) return Results.Conflict(new { error = "تنظیمات مدل یا رضایت انتقال داده معتبر نیست." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            if (input.Enabled && source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "ابتدا منبع را تأیید کنید." });
            var policy = await db.Set<SiteStructurePolicy>().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
            if ((policy?.Revision ?? 0) != input.Revision) return Results.Conflict(new { error = "تنظیمات تغییر کرده است؛ دوباره دریافت کنید." });
            if (policy is null) { policy = new SiteStructurePolicy { SourceId = sourceId }; db.Set<SiteStructurePolicy>().Add(policy); }
            else { if (policy.Revision == int.MaxValue) return Results.Conflict(); policy.Revision++; }
            policy.Enabled = input.Enabled;
            if (input.Enabled) { policy.Provider = settings!.Provider; policy.Model = settings.Model; }
            policy.ExternalTransferAuthorized = input.Enabled && policy.Provider == "OpenAI" && input.AllowExternalTransfer;
            policy.UpdatedBy = actor; policy.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            if (input.Enabled) {
                var candidates = await db.IndexedSourcePages.AsNoTracking().Where(x => x.SourceId == sourceId && x.HttpStatus >= 200 && x.HttpStatus < 300).OrderByDescending(x => x.PageType == "BusinessDetail").ThenByDescending(x => x.LastObservedAt).Take(20).ToListAsync(ct);
                foreach (var page in candidates)
                    if (await SiteStructureEnqueue.TryEnqueueAsync(db, page.LastRunId, source, page.Url, ct, force: true) is not null) break;
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new { enabled = policy.Enabled, provider = policy.Provider, model = policy.Model, externalTransferAuthorized = policy.ExternalTransferAuthorized, revision = policy.Revision, updatedBy = policy.UpdatedBy, updatedAt = policy.UpdatedAt });
        });
        group.MapGet("/structure-ai-jobs", async (Guid sourceId, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var prefix = $"structure:{sourceId:N}:";
            var query = db.QueuedJobs.AsNoTracking().Where(x => x.Kind == SiteStructureHandler.Kind && x.IdempotencyKey.StartsWith(prefix));
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).Select(x => new { x.Id, x.Status, x.Attempts, x.LastErrorCode, x.CreatedAt, x.CompletedAt }).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
        group.MapPost("/structure-ai-jobs/{jobId:guid}/retry", async (Guid sourceId, Guid jobId, EllamDbContext db, AiSettingsStore settings, CancellationToken ct) => {
            var result = await SiteStructureRetry.TryAsync(db, settings, sourceId, jobId, ct);
            return result switch {
                SiteStructureRetryResult.Queued or SiteStructureRetryResult.AlreadyPending => Results.Ok(new { id = jobId, status = "Pending" }),
                SiteStructureRetryResult.NotFound => Results.NotFound(),
                SiteStructureRetryResult.PolicyChanged => Results.Conflict(new { error = "منبع، تنظیمات مدل یا رضایت انتقال تغییر کرده است؛ تنظیمات تحلیل را دوباره بررسی کنید." }),
                SiteStructureRetryResult.ProposalExists => Results.Conflict(new { error = "نتیجه این تحلیل قبلاً ثبت شده است." }),
                _ => Results.Conflict(new { error = "این تحلیل در وضعیت قابل تلاش مجدد نیست." })
            };
        });
        group.MapGet("/structure-ai-proposals", async (Guid sourceId, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var query = db.Set<SiteStructureProposal>().AsNoTracking().Where(x => x.SourceId == sourceId);
            var total = await query.CountAsync(ct);
            var sourceRevision = await db.DiscoverySources.AsNoTracking().Where(x => x.Id == sourceId).Select(x => x.Revision).SingleAsync(ct);
            var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.JobId).Skip((p - 1) * size).Take(size).Join(db.Set<WebsiteProfileVersion>().AsNoTracking(), x => x.ProfileId, profile => profile.Id, (x, profile) => new { proposal = x, profile }).ToListAsync(ct);
            // A profile created for an earlier source revision cannot be used by
            // the current crawler and must not hide a candidate's review state.
            var activeRules = await db.Set<WebsiteProfileVersion>().AsNoTracking().Where(x => x.SourceId == sourceId && x.SourceRevision == sourceRevision && x.IsActive).Select(x => x.RulesJson).ToListAsync(ct);
            var activeScopes = activeRules.Where(WebsiteProfileRules.IsValid).Select(WebsiteProfileScope.Key).ToHashSet(StringComparer.Ordinal);
            var items = rows.Select(row => new { id = row.proposal.JobId, row.proposal.SourceId, row.proposal.ProfileId, sourceRevision = row.profile.SourceRevision, row.proposal.SourceUrl, row.proposal.PolicyRevision, row.proposal.EvidenceJson, row.proposal.SampleHash, row.proposal.Provider, row.proposal.Model, row.proposal.CreatedAt, row.proposal.PageType, row.proposal.ValidationCode, row.proposal.ValidationSampleCount, row.proposal.ValidationConfirmedCount, isActive = row.profile.IsActive, activationCode = ActivationCode(row.profile, sourceRevision, activeScopes) }).ToArray();
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
    }
}



