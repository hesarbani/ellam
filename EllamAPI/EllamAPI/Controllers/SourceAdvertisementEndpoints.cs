using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class SourceAdvertisementEndpoints
{
    public static void MapSourceAdvertisementEndpoints(this WebApplication app)
    {
        app.MapAdvertisementReviewEndpoints();
        app.MapGet("/api/v1/source-advertisements/categories", async (Guid sourceId, string? search, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1;
            var size = pageSize ?? 20;
            if (sourceId == Guid.Empty || current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150)
                return Results.BadRequest(new { error = "پارامتر جستجو یا صفحه‌بندی معتبر نیست." });
            var query = db.SourceCategories.AsNoTracking().Where(x => x.SourceId == sourceId);
            if (!string.IsNullOrWhiteSpace(search)) { var term = search.Trim(); query = query.Where(x => x.Name.Contains(term)); }
            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
                .Select(x => new { x.Id, x.Name, x.ParentId }).ToArrayAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        }).RequireAuthorization();
        app.MapGet("/api/v1/source-advertisements", async (Guid? sourceId, Guid? categoryId, bool? pendingOnly, HttpContext context, string? search, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1;
            var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150)
                return Results.BadRequest(new { error = "پارامتر جستجو یا صفحه‌بندی معتبر نیست." });
            var canReview = context.User.IsInRole(AppRoles.Owner) || context.User.IsInRole(AppRoles.Admin);
            if (pendingOnly == true && !canReview) return Results.Forbid();
            context.Response.Headers.CacheControl = "no-store";
            var pending = db.AdvertisementPartyReviews.Where(r => r.Status == "Pending");
            var query = db.SourceAdvertisements.AsNoTracking().AsQueryable();
            if (pendingOnly == true) query = query.Where(x => pending.Any(r => r.AdvertisementId == x.Id));
            if (sourceId.HasValue) query = query.Where(x => x.SourceId == sourceId.Value);
            if (categoryId.HasValue) query = query.Where(x => x.SourceCategoryId == categoryId.Value);
            if (!string.IsNullOrWhiteSpace(search)) { var term = search.Trim(); query = query.Where(x => x.Title.Contains(term)); }
            var total = await query.CountAsync(ct);
            var rows = await query.OrderByDescending(x => x.ObservedAt).ThenBy(x => x.Id)
                .Skip((current - 1) * size).Take(size)
                .Select(x => new { x.Id, x.SourceId, x.ExternalId, x.Url, x.Title, x.Description, x.SourceCategoryId, x.CategoryPathJson, x.ObservedAt,
                    Phones = x.Phones.OrderBy(p => p.Number).Select(p => p.Number).ToArray(),
                    PartyKind = db.Set<Domain.AdvertisementPartyLink>().Where(p => p.AdvertisementId == x.Id)
                        .Select(p => p.ContactId != null ? "Person" : "Business").FirstOrDefault(),
                    SourceName = db.DiscoverySources.Where(s => s.Id == x.SourceId).Select(s => s.Name).FirstOrDefault(),
                    ReviewId = canReview ? pending.Where(r => r.AdvertisementId == x.Id).Select(r => (Guid?)r.Id).FirstOrDefault() : null,
                    ReviewReason = pending.Where(r => r.AdvertisementId == x.Id)
                        .Select(r => r.Reason).FirstOrDefault() }).ToListAsync(ct);
            return Results.Ok(new { items = rows, total, canReview, page = current, pageSize = size });
        }).RequireAuthorization();
    }
}
