using Application;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class SourcePageIndexEndpoints
{
    public static void MapSourcePageIndexEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/pages")
            .RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/", async (Guid sourceId, int? page, int? pageSize, string? search, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1;
            var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 200)
                return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var query = db.IndexedSourcePages.AsNoTracking().Where(x => x.SourceId == sourceId);
            if (!string.IsNullOrWhiteSpace(search)) {
                var term = search.Trim();
                query = query.Where(x => x.Url.Contains(term) || (x.Title != null && x.Title.Contains(term)));
            }
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.LastObservedAt).ThenBy(x => x.Id)
                .Skip((p - 1) * size).Take(size)
                .Select(x => new { x.Id, x.SourceId, x.LastRunId, x.Url, x.UrlHash, x.Title, x.PageType, x.HttpStatus, x.ContentType, x.FirstObservedAt, x.LastObservedAt, hasSnapshot = x.PublicObservationJson != null }).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
    }
}
