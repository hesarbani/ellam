using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record MarketStudyInput(string? Title, Guid? ProductId, string? Question, string? Findings, string[]? EvidenceUrls, int? Revision);
public static class MarketStudyEndpoints
{
    public static void MapMarketStudyEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/market-studies").RequireAuthorization();
        group.MapGet("/{id:guid}", async (Guid id, EllamDbContext db, CancellationToken ct) => {
            var item = await db.MarketStudies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            return item is null ? Results.NotFound() : Results.Ok(View(item));
        });
        group.MapGet("/", async (int? page, int? pageSize, string? search, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20; var term = search?.Trim() ?? "";
            if (p is < 1 or > 1000000 || size is < 1 or > 100 || term.Length > 150) return Results.BadRequest();
            var q = db.MarketStudies.AsNoTracking().Where(x => term == "" || x.Title.Contains(term) || x.Question.Contains(term) || x.Findings.Contains(term));
            var total = await q.CountAsync(ct); var items = await q.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items = items.Select(View), total, page = p, pageSize = size });
        });
        group.MapPost("/", async (MarketStudyInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (Validate(input, true, out var error) is false) return Results.BadRequest(new { error });
            if (input.ProductId is { } productId && !await db.Products.AnyAsync(x => x.Id == productId, ct)) return Results.BadRequest(new { error = "محصول انتخاب‌شده وجود ندارد." });
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            var item = new MarketStudy(); Apply(item, input, actor); db.MarketStudies.Add(item); await db.SaveChangesAsync(ct); return Results.Ok(View(item));
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPut("/{id:guid}", async (Guid id, MarketStudyInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (!Validate(input, false, out var error)) return Results.BadRequest(new { error });
            if (input.ProductId is { } productId && !await db.Products.AnyAsync(x => x.Id == productId, ct)) return Results.BadRequest(new { error = "محصول انتخاب‌شده وجود ندارد." });
            var item = await db.MarketStudies.SingleOrDefaultAsync(x => x.Id == id, ct); if (item is null) return Results.NotFound();
            if (item.Revision != input.Revision || item.Status == "Archived") return Results.Conflict(new { error = "مطالعه تغییر کرده یا بایگانی شده است؛ دوباره بارگذاری کنید." });
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            Apply(item, input, actor); item.Status = "Draft"; item.Revision++; item.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); return Results.Ok(View(item)); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPost("/{id:guid}/review", async (Guid id, int revision, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (revision < 1) return Results.BadRequest(); var item = await db.MarketStudies.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return Results.NotFound(); if (item.Revision != revision || item.Status != "Draft") return Results.Conflict();
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            item.Status = "Reviewed"; item.Revision++; item.UpdatedAt = DateTimeOffset.UtcNow; item.UpdatedBy = actor;
            try { await db.SaveChangesAsync(ct); return Results.Ok(View(item)); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPost("/{id:guid}/archive", async (Guid id, int revision, EllamDbContext db, CancellationToken ct) => {
            if (revision < 1) return Results.BadRequest(); var item = await db.MarketStudies.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return Results.NotFound(); if (item.Revision != revision) return Results.Conflict();
            item.Status = "Archived"; item.Revision++; item.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); return Results.Ok(View(item)); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
    private static bool Validate(MarketStudyInput input, bool creating, out string error)
    {
        error = "عنوان، سؤال، یافته و نشانی شواهد را بررسی کنید.";
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 200 || string.IsNullOrWhiteSpace(input.Question) || input.Question.Trim().Length > 1000 || string.IsNullOrWhiteSpace(input.Findings) || input.Findings.Trim().Length > 10000 || (creating ? input.Revision is not null : input.Revision is null or < 1) || input.EvidenceUrls is null or { Length: > 10 }) return false;
        foreach (var value in input.EvidenceUrls) if (value.Length > 1000 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        return true;
    }
    private static void Apply(MarketStudy item, MarketStudyInput input, string actor) { item.Title = input.Title!.Trim(); item.ProductId = input.ProductId; item.Question = input.Question!.Trim(); item.Findings = input.Findings!.Trim(); item.EvidenceUrls = string.Join('\n', input.EvidenceUrls!.Select(x => x.Trim())); item.UpdatedBy = actor; }
    private static object View(MarketStudy item) => new { item.Id, item.Title, item.ProductId, item.Question, item.Findings, EvidenceUrls = item.EvidenceUrls.Split('\n', StringSplitOptions.RemoveEmptyEntries), item.Status, item.Revision, item.CreatedAt, item.UpdatedAt, item.UpdatedBy };
}
