using System.Security.Claims;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record ExtractedFieldReviewInput(string Decision, int Revision);
public sealed record CreateExtractedEntityInput(int SourceRevision, string SourceUrl, string EntityType, string SourceEntityKey, IReadOnlyList<ExtractedFieldInput> Fields, bool PublicInformationConfirmed);
public static class ExtractedEntityEndpoints
{
    public static void MapExtractedEntityEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/extracted-entities").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        // Explicit human assertion of public information. This does not independently verify privacy or rights.
        group.MapPost("/", async (Guid sourceId, CreateExtractedEntityInput input, EllamDbContext db, CancellationToken ct) => {
            if (!input.PublicInformationConfirmed) return Results.BadRequest(new { error = "تأیید عمومی و مجاز بودن اطلاعات لازم است." });
            var observation = new ExtractedEntityInput(sourceId, input.SourceRevision, input.SourceUrl, input.EntityType, input.SourceEntityKey, input.Fields);
            if (!ExtractedEntityValidation.IsValid(observation)) return Results.BadRequest(new { error = "اطلاعات یا شاهد معتبر نیست." });
            try {
                var id = await new ExtractedEntityStore(db).StoreAsync(observation, ct);
                return Results.Ok(new { id, status = "PendingReview" });
            }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "منبع تأیید نشده، تغییر کرده یا نشانی خارج از محدوده است." }); }
            catch (ArgumentException) { return Results.BadRequest(new { error = "اطلاعات مشاهده معتبر نیست." }); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 }) { return Results.Conflict(new { error = "ثبت هم‌زمان رخ داده است؛ دوباره تلاش کنید." }); }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 1205) { return Results.Conflict(new { error = "ثبت هم‌زمان رخ داده است؛ دوباره تلاش کنید." }); }
        });
        group.MapGet("/", async (Guid sourceId, int? page, int? pageSize, string? type, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100 || (type?.Length ?? 0) > 64) return Results.BadRequest();
            if (!await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id == sourceId, ct)) return Results.NotFound();
            var query = db.Set<ExtractedEntity>().AsNoTracking().Where(x => x.SourceId == sourceId);
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(x => x.EntityType == type);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.LastObservedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
        group.MapGet("/{id:guid}/fields", async (Guid sourceId, Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) => {
            var p = page ?? 1; var size = pageSize ?? 20;
            if (p is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            if (!await db.Set<ExtractedEntity>().AsNoTracking().AnyAsync(x => x.Id == id && x.SourceId == sourceId, ct)) return Results.NotFound();
            var query = db.Set<ExtractedFieldObservation>().AsNoTracking().Where(x => x.EntityId == id);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.ObservedAt).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new { items, totalCount = total, page = p, pageSize = size });
        });
        group.MapPost("/{id:guid}/fields/{fieldId:guid}/review", async (Guid sourceId, Guid id, Guid fieldId, ExtractedFieldReviewInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor) || actor.Length > 450) return Results.Unauthorized();
            if (input.Decision is not ("Approved" or "Rejected") || input.Revision < 1) return Results.BadRequest();
            var field = await (from observation in db.Set<ExtractedFieldObservation>() join entity in db.Set<ExtractedEntity>() on observation.EntityId equals entity.Id where entity.SourceId == sourceId && entity.Id == id && observation.Id == fieldId select observation).SingleOrDefaultAsync(ct);
            if (field is null) return Results.NotFound();
            if (field.Revision != input.Revision || field.Revision == int.MaxValue) return Results.Conflict();
            var now = DateTimeOffset.UtcNow;
            field.ReviewStatus = input.Decision; field.ReviewedBy = actor; field.ReviewedAt = now; field.Revision++;
            db.Set<ExtractedFieldReviewEvent>().Add(new ExtractedFieldReviewEvent { ObservationId = field.Id, Revision = field.Revision, Decision = input.Decision, ActorId = actor, OccurredAt = now });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            return Results.Ok(field);
        });
    }
}
