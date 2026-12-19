using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record KnowledgeDocumentInput(string? Title, string? Content, int? Revision);
public sealed record KnowledgeDocumentAction(int Revision);

public static class KnowledgeDocumentEndpoints
{
    public static void MapKnowledgeDocumentEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/products/{productId:guid}/documents").RequireAuthorization();
        group.MapGet("/search", async (Guid productId, string? query, int? page, int? pageSize, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            var text = query?.Trim(); var current = page ?? 1; var size = pageSize ?? 20;
            if (string.IsNullOrEmpty(text) || text.Length > 150 || current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.Products.AsNoTracking().AnyAsync(x => x.Id == productId, ct)) return Results.NotFound();
            var privileged = CanReadFiles(user);
            var matches = from chunk in db.Set<KnowledgeDocumentChunk>().AsNoTracking() join doc in db.Set<KnowledgeDocument>().AsNoTracking() on chunk.DocumentId equals doc.Id where doc.ProductId == productId && (privileged || doc.SourceFileId == null) && doc.Status == "Approved" && doc.Revision == chunk.Revision && chunk.Content.Contains(text) select new { chunk.Id, chunk.DocumentId, doc.Title, doc.SourceFileName, chunk.Revision, chunk.Position, chunk.Content };
            var total = await matches.CountAsync(ct); var items = await matches.OrderBy(x => x.Title).ThenBy(x => x.Position).Skip((current - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapGet("/", async (Guid productId, int? page, int? pageSize, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.Products.AsNoTracking().AnyAsync(x => x.Id == productId, ct)) return Results.NotFound();
            var privileged = CanReadFiles(user);
            var query = db.Set<KnowledgeDocument>().AsNoTracking().Where(x => x.ProductId == productId && (privileged || (x.SourceFileId == null && x.Status == "Approved")));
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size).Select(x => new { x.Id, x.Title, x.Status, x.Revision, x.UpdatedAt }).ToListAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapGet("/{id:guid}", async (Guid productId, Guid id, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => { var privileged = CanReadFiles(user); return await db.Set<KnowledgeDocument>().AsNoTracking().SingleOrDefaultAsync(x => x.ProductId == productId && x.Id == id && (privileged || (x.SourceFileId == null && x.Status == "Approved")), ct) is { } document ? Results.Ok(document) : Results.NotFound(); });
        group.MapGet("/{id:guid}/versions", async (Guid productId, Guid id, int? page, int? pageSize, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            var privileged = CanReadFiles(user);
            if (!await db.Set<KnowledgeDocument>().AsNoTracking().AnyAsync(x => x.ProductId == productId && x.Id == id && (privileged || (x.SourceFileId == null && x.Status == "Approved")), ct)) return Results.NotFound();
            var query = db.Set<KnowledgeDocumentVersion>().AsNoTracking().Where(x => x.DocumentId == id && (privileged || (x.SourceFileId == null && x.Status == "Approved")));
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.Revision).Skip((current - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapPost("/", async (Guid productId, KnowledgeDocumentInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (!Valid(input)) return Results.BadRequest(new { error = "عنوان و متن معتبر لازم است؛ متن حداکثر ۵۰۰۰۰ نویسه است." });
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            if (!await db.Products.AnyAsync(x => x.Id == productId, ct)) return Results.NotFound();
            var document = new KnowledgeDocument { ProductId = productId, Title = input.Title!.Trim(), Content = input.Content!.Trim(), UpdatedBy = actor };
            db.Add(document); db.Add(Snapshot(document, actor));
            try { await db.SaveChangesAsync(ct); return Results.Ok(document); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number == 547) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPut("/{id:guid}", async (Guid productId, Guid id, KnowledgeDocumentInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (!Valid(input) || input.Revision is null or < 1) return Results.BadRequest();
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            var document = await db.Set<KnowledgeDocument>().SingleOrDefaultAsync(x => x.Id == id && x.ProductId == productId, ct);
            if (document is null || document.Revision != input.Revision || document.Status == "Archived") return Results.Conflict();
            document.Title = input.Title!.Trim(); document.Content = input.Content!.Trim(); document.Status = "Draft"; document.Revision++; document.UpdatedAt = DateTimeOffset.UtcNow; document.UpdatedBy = actor; db.Add(Snapshot(document, actor));
            try { await db.SaveChangesAsync(ct); return Results.Ok(document); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); } catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 2601 or 2627) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPost("/{id:guid}/{action}", async (Guid productId, Guid id, string action, KnowledgeDocumentAction input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) => {
            if (action is not ("approve" or "archive") || input.Revision < 1) return Results.BadRequest();
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            var document = await db.Set<KnowledgeDocument>().SingleOrDefaultAsync(x => x.Id == id && x.ProductId == productId, ct);
            if (document is null || document.Revision != input.Revision || document.Status == "Archived" || action == "approve" && document.Status != "Draft") return Results.Conflict();
            document.Status = action == "approve" ? "Approved" : "Archived"; document.Revision++; document.UpdatedAt = DateTimeOffset.UtcNow; document.UpdatedBy = actor; db.Add(Snapshot(document, actor));
            if (action == "approve") {
                for (var start = 0; start < document.Content.Length; start += 1000) {
                    var length = Math.Min(1000, document.Content.Length - start);
                    if (start + length < document.Content.Length && char.IsHighSurrogate(document.Content[start + length - 1]) && char.IsLowSurrogate(document.Content[start + length])) length--;
                    db.Add(new KnowledgeDocumentChunk { DocumentId = document.Id, Revision = document.Revision, Position = start, Content = document.Content.Substring(start, length) });
                    if (length < 1000 && start + length < document.Content.Length) start--;
                }
            }
            try { await db.SaveChangesAsync(ct); return Results.Ok(document); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); } catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 2601 or 2627) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
    private static bool Valid(KnowledgeDocumentInput input) => !string.IsNullOrWhiteSpace(input.Title) && input.Title.Trim().Length <= 200 && !string.IsNullOrWhiteSpace(input.Content) && input.Content.Trim().Length <= 50000;
    private static bool CanReadFiles(ClaimsPrincipal user) => user.IsInRole(AppRoles.Owner) || user.IsInRole(AppRoles.Admin);
    private static KnowledgeDocumentVersion Snapshot(KnowledgeDocument document, string actor) => new() { DocumentId = document.Id, Revision = document.Revision, Title = document.Title, Content = document.Content, Status = document.Status, ActorId = actor, SourceFileId = document.SourceFileId, SourceFileName = document.SourceFileName };
}
