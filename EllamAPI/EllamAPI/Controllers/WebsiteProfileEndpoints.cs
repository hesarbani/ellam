using System.Data;
using System.Security.Claims;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using EllamAPI.BackgroundJobs;
using System.Text.Json;

namespace EllamAPI;

public sealed record CreateWebsiteProfileInput(string RulesJson);
public sealed record ReprocessProfileInput(Guid RequestId);

public static class WebsiteProfileEndpoints
{
    public static bool CanApproveAiProposal(string? pageType, string? validationCode)
        => pageType is "BusinessDetail" or "Legacy" or "Listing" or "Category" && validationCode == "VALIDATED";
    // Explicit, idempotent request: creates a new bounded-frontier run and
    // never modifies existing runs or their paused/cancelled queue jobs.
    public static async Task<IResult> Reprocess(Guid sourceId, Guid id, ReprocessProfileInput input, EllamDbContext db, CancellationToken ct)
    {
        if (input.RequestId == Guid.Empty) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
        if (source is null) return Results.NotFound();
        var profile = await db.WebsiteProfileVersions.SingleOrDefaultAsync(x => x.Id == id && x.SourceId == sourceId, ct);
        if (profile is null) return Results.NotFound();
        if (source.Status != SourceReviewStatus.Approved || !profile.IsActive || profile.ApprovedAt is null || string.IsNullOrWhiteSpace(profile.ApprovedBy) || profile.SourceRevision != source.Revision || !WebsiteProfileRules.IsValid(profile.RulesJson))
            return Results.Conflict(new { error = "منبع یا نسخه پروفایل برای بازپردازش معتبر و فعال نیست." });
        var existing = await db.CrawlRuns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.RequestId, ct);
        if (existing is not null)
        {
            var existingJob = await db.QueuedJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == existing.JobId, ct);
            if (existing.SourceId != sourceId || existingJob?.IdempotencyKey != $"profile:{id:N}:{input.RequestId:N}") return Results.Conflict();
            return Results.Ok(new { existing.Id, existing.SourceId, existing.Status, duplicate = true });
        }
        using var rules = JsonDocument.Parse(profile.RulesJson);
        var prefixes = rules.RootElement.GetProperty("pageTypes").EnumerateArray().Select(x => x.GetProperty("urlPrefix").GetString()!).Where(x => x.TrimEnd('/').Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (prefixes.Length == 0) return Results.Conflict(new { error = "پروفایل باید محدوده مشخصی غیر از ریشه سایت داشته باشد." });
        var targetType = WebsiteProfileScope.Kind(profile.RulesJson);
        if (targetType == "Mixed") return Results.Conflict(new { error = "نوع صفحه پروفایل مبهم است." });
        var otherRules = await db.WebsiteProfileVersions.AsNoTracking().Where(x => x.SourceId == sourceId && x.SourceRevision == source.Revision && x.Id != id && x.IsActive).Select(x => x.RulesJson).ToListAsync(ct);
        // Unknown pages cannot select detail rules when another page type is
        // active: do not seed them into a run that would immediately stop.
        var allowUnknown = targetType == "BusinessDetail" && !otherRules.Any(x => WebsiteProfileRules.IsValid(x) && WebsiteProfileScope.Kind(x) is "Listing" or "Category");
        var access = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (access is not null && access.Mode != "Public") return Results.Conflict(new { error = "بازپردازش پروفایل برای دسترسی محافظت‌شده پشتیبانی نمی‌شود." });
        var run = new CrawlRun { Id = input.RequestId, SourceId = sourceId, SourceRevision = source.Revision, AccessRevision = access?.Revision ?? 0, MaxPages = int.MaxValue, MaxDepth = 0 };
        run.JobId = await new SqlJobQueue(db).EnqueueAsync(CrawlHandler.Kind, $"profile:{id:N}:{run.Id:N}", run.Id.ToString("D"), DateTimeOffset.UtcNow, ct);
        db.CrawlRuns.Add(run);
        await db.SaveChangesAsync(ct);
        var authority = new Uri(source.BaseUrl).GetLeftPart(UriPartial.Authority);
        foreach (var prefix in prefixes)
        {
            var scoped = authority + prefix.TrimEnd('/');
            // Prefix boundaries prevent /profile from matching /profile-other.
            var slash = scoped + "/"; var question = scoped + "?";
            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO [CrawlPages] ([Id],[RunId],[Url],[UrlHash],[Depth],[Processed],[SourceCategoryId],[CategoryAmbiguous])
                SELECT NEWID(), {run.Id}, p.[Url], p.[UrlHash], 0, 0, NULL, 0 FROM [IndexedSourcePages] p
                WHERE p.[SourceId]={sourceId} AND (p.[Url]={scoped} OR LEFT(p.[Url], LEN({slash}))={slash} OR LEFT(p.[Url], LEN({question}))={question})
                AND ((p.[PageType]={targetType} AND EXISTS (SELECT 1 FROM [CrawlRuns] observed WHERE observed.[Id]=p.[LastRunId] AND observed.[SourceId]={sourceId} AND observed.[SourceRevision]={source.Revision}))
                    OR ({allowUnknown} = 1 AND (p.[PageType] IS NULL OR NOT EXISTS (SELECT 1 FROM [CrawlRuns] observed WHERE observed.[Id]=p.[LastRunId] AND observed.[SourceId]={sourceId} AND observed.[SourceRevision]={source.Revision}))))
                AND NOT EXISTS (SELECT 1 FROM [CrawlPages] c WHERE c.[RunId]={run.Id} AND c.[UrlHash]=p.[UrlHash])", ct);
        }
        var count = await db.CrawlPages.CountAsync(x => x.RunId == run.Id, ct);
        if (count == 0) { await tx.RollbackAsync(ct); return Results.Conflict(new { error = "صفحه‌ای در محدوده پروفایل پیدا نشد." }); }
        await tx.CommitAsync(ct);
        return Results.Accepted(value: new { run.Id, run.SourceId, run.Status, pages = count, duplicate = false });
    }

    public static void MapWebsiteProfileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/website-profiles")
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));

        group.MapPost("/analyze-page", SourcePageAiEndpoint.Handle);
        group.MapPost("/{id:guid}/reprocess", Reprocess);

        group.MapGet("/", async (Guid sourceId, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var query = db.Set<WebsiteProfileVersion>().AsNoTracking().Where(x => x.SourceId == sourceId);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.Version).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });

        // This endpoint accepts a proposal only. It never executes selectors or contacts an AI provider.
        group.MapPost("/", async (Guid sourceId, CreateWebsiteProfileInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor) || actor.Length > 450) return Results.Unauthorized();
            if (!WebsiteProfileRules.IsValid(input.RulesJson)) return Results.BadRequest(new { error = "قوانین پروفایل معتبر نیست." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            var latest = await db.Set<WebsiteProfileVersion>().Where(x => x.SourceId == sourceId).Select(x => (int?)x.Version).MaxAsync(ct) ?? 0;
            if (latest == int.MaxValue) return Results.Conflict();
            var profile = new WebsiteProfileVersion { SourceId = sourceId, SourceRevision = source.Revision, Version = latest + 1, RulesJson = input.RulesJson, ScopeKey = WebsiteProfileScope.Key(input.RulesJson), CreatedBy = actor };
            db.Set<WebsiteProfileVersion>().Add(profile);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/sources/{sourceId}/website-profiles/{profile.Id}", profile);
        });

        group.MapGet("/{id:guid}", async (Guid sourceId, Guid id, EllamDbContext db, CancellationToken ct) => {
            var profile = await db.Set<WebsiteProfileVersion>().AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId && x.Id == id, ct);
            return profile is null ? Results.NotFound() : Results.Ok(profile);
        });

        group.MapPost("/{id:guid}/approve", async (Guid sourceId, Guid id, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor) || actor.Length > 450) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == sourceId, ct);
            if (source is null) return Results.NotFound();
            var selected = await db.Set<WebsiteProfileVersion>().SingleOrDefaultAsync(x => x.SourceId == sourceId && x.Id == id, ct);
            if (selected is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved || source.Revision != selected.SourceRevision)
                return Results.Conflict(new { error = "منبع تأیید نشده یا از زمان تهیه این نسخه تغییر کرده است." });
            if (!WebsiteProfileRules.IsValid(selected.RulesJson)) return Results.Conflict(new { error = "قوانین ذخیره‌شده معتبر نیست." });
            var proposal = await db.Set<SiteStructureProposal>().AsNoTracking().Where(x => x.ProfileId == selected.Id).Select(x => new { x.PageType, x.ValidationCode }).SingleOrDefaultAsync(ct);
            if (proposal is not null && !CanApproveAiProposal(proposal.PageType, proposal.ValidationCode))
                return Results.Conflict(new { error = "پیشنهاد هوشمند هنوز روی نمونه‌های مستقل اعتبارسنجی نشده است و امکان فعال‌سازی آن وجود ندارد." });
            if (!selected.IsActive)
            {
                var previous = await db.Set<WebsiteProfileVersion>().Where(x => x.SourceId == sourceId && x.IsActive).ToListAsync(ct);
                var scopeKey = WebsiteProfileScope.Key(selected.RulesJson);
                foreach (var active in previous.Where(x => WebsiteProfileRules.IsValid(x.RulesJson) && WebsiteProfileScope.Key(x.RulesJson) == scopeKey)) active.IsActive = false;
                if (previous.Any(x => !x.IsActive)) await db.SaveChangesAsync(ct);
                // Preserve active older profiles while upgrading their scope
                // identities before the unique index is used for this version.
                foreach (var active in previous.Where(x => x.IsActive && WebsiteProfileRules.IsValid(x.RulesJson)))
                    active.ScopeKey = WebsiteProfileScope.Key(active.RulesJson);
                await db.SaveChangesAsync(ct);
                selected.ScopeKey = scopeKey;
                selected.IsActive = true; selected.ApprovedBy = actor; selected.ApprovedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(selected);
        });
    }
}
