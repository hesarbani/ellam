using System.Data;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class BusinessCategoryEndpoints
{
    public static void MapBusinessCategoryEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/business-categories").RequireAuthorization();
        group.MapGet("/{id:guid}/sources", async (Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.BusinessCategories.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            var q = from c in db.SourceCategories.AsNoTracking() join source in db.DiscoverySources.AsNoTracking() on c.SourceId equals source.Id where c.CategoryId == id select new { c.Id, c.Name, c.ParentId, c.CategoryUrl, c.EvidenceUrl, c.ObservedAt, c.SourceId, SourceName = source.Name };
            var total = await q.CountAsync(ct);
            var items = await q.OrderByDescending(x => x.ObservedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
        group.MapGet("/", async (int? page, int? pageSize, string? search, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            var q = db.BusinessCategories.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search.Trim()));
            var total = await q.CountAsync(ct);
            var items = await (from c in q join parent in db.BusinessCategories.AsNoTracking() on c.ParentId equals (Guid?)parent.Id into parents from parent in parents.DefaultIfEmpty() orderby c.Name, c.Id select new { c.Id, c.Name, c.ParentId, ParentName = parent == null ? null : parent.Name }).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
        group.MapGet("/tree", async (EllamDbContext db, CancellationToken ct) => {
            var rows = await db.BusinessCategories.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).Take(5001).ToListAsync(ct);
            if (rows.Count > 5000) return Results.Problem("تعداد دسته‌ها از حد مجاز نمایش درخت بیشتر است؛ از فهرست صفحه‌بندی‌شده استفاده کنید.", statusCode: 422);
            var counts = await db.Organizations.AsNoTracking()
                .Where(o => o.CategoryId.HasValue && o.MergedIntoOrganizationId == null)
                .GroupBy(o => o.CategoryId!.Value)
                .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Count, ct);
            var nodes = rows.ToDictionary(x => x.Id, x => new BusinessCategoryNode(x.Id, x.Name, x.ParentId, counts.GetValueOrDefault(x.Id)));
            var roots = new List<BusinessCategoryNode>();
            foreach (var node in nodes.Values) { if (node.ParentId is { } id && nodes.TryGetValue(id, out var parent)) parent.Children.Add(node); else roots.Add(node); }
            return Results.Ok(roots);
        });
        group.MapPost("/", async (BusinessCategoryInput input, EllamDbContext db, CancellationToken ct) => {
            var error = Validate(input); if (error is not null) return Results.BadRequest(new { error });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var ancestors = await db.BusinessCategories.AsNoTracking().ToListAsync(ct);
            var byId = ancestors.ToDictionary(x => x.Id);
            var depth = 1; var current = input.ParentId; var visited = new HashSet<Guid>();
            while (current is { } parent) { if (!visited.Add(parent) || !byId.TryGetValue(parent, out var ancestor)) return Results.BadRequest(new { error = "دسته پدر معتبر نیست." }); if (++depth > 20) return Results.BadRequest(new { error = "حداکثر عمق دسته‌بندی ۲۰ سطح است." }); current = ancestor.ParentId; }
            if (await db.BusinessCategories.AnyAsync(x => x.ParentId == input.ParentId && x.Name == input.Name.Trim(), ct)) return Results.Conflict(new { error = "دسته‌ای با این نام در همین سطح وجود دارد." });
            var item = new BusinessCategory { Name = input.Name.Trim(), ParentId = input.ParentId }; db.BusinessCategories.Add(item); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(item);
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPut("/{id:guid}", async (Guid id, BusinessCategoryInput input, EllamDbContext db, CancellationToken ct) => {
            var error = Validate(input); if (error is not null) return Results.BadRequest(new { error });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var all = await db.BusinessCategories.ToListAsync(ct); var item = all.SingleOrDefault(x => x.Id == id); if (item is null) return Results.NotFound();
            if (await db.BusinessCategories.AnyAsync(x => x.Id != id && x.ParentId == input.ParentId && x.Name == input.Name.Trim(), ct)) return Results.Conflict(new { error = "دسته‌ای با این نام در همین سطح وجود دارد." });
            var byId = all.ToDictionary(x => x.Id); var visited = new HashSet<Guid>(); var current = input.ParentId; var parentDepth = 0;
            while (current is { } parent) { if (parent == id || !visited.Add(parent)) return Results.BadRequest(new { error = "انتخاب دسته پدر باعث ایجاد چرخه می‌شود." }); if (!byId.TryGetValue(parent, out var ancestor)) return Results.BadRequest(new { error = "دسته پدر وجود ندارد." }); parentDepth++; current = ancestor.ParentId; }
            var descendants = all.Where(x => x.ParentId.HasValue).GroupBy(x => x.ParentId!.Value).ToDictionary(x => x.Key, x => x.ToArray());
            var pending = new Queue<(Guid Id, int Depth)>(); pending.Enqueue((id, parentDepth + 1));
            while (pending.TryDequeue(out var entry)) { if (entry.Depth > 20) return Results.BadRequest(new { error = "حداکثر عمق دسته‌بندی ۲۰ سطح است." }); if (descendants.TryGetValue(entry.Id, out var children)) foreach (var child in children) pending.Enqueue((child.Id, entry.Depth + 1)); }
            item.Name = input.Name.Trim(); item.ParentId = input.ParentId; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.Ok(item);
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapDelete("/{id:guid}", async (Guid id, EllamDbContext db, CancellationToken ct) => {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var item = await db.BusinessCategories.SingleOrDefaultAsync(x => x.Id == id, ct); if (item is null) return Results.NotFound();
            if (await db.BusinessCategories.AnyAsync(x => x.ParentId == id, ct) || await db.Organizations.AnyAsync(x => x.CategoryId == id, ct) || await db.SourceCategories.AnyAsync(x => x.CategoryId == id, ct)) return Results.Conflict(new { error = "دسته دارای زیرمجموعه، کسب‌وکار یا منشأ است و حذف نمی‌شود." });
            db.BusinessCategories.Remove(item); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
    private static string? Validate(BusinessCategoryInput input) => string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150 ? "نام دسته باید بین ۱ تا ۱۵۰ نویسه باشد." : null;
}
public sealed record BusinessCategoryInput(string Name, Guid? ParentId);
public sealed record BusinessCategoryNode(Guid Id, string Name, Guid? ParentId, int OrganizationCount)
{
    public List<BusinessCategoryNode> Children { get; } = [];
}
