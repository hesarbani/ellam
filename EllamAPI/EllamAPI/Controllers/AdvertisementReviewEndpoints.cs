using System.Data;
using System.Security.Claims;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class AdvertisementReviewEndpoints
{
    public static void MapAdvertisementReviewEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/advertisement-party-reviews")
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/", async (int? page, int? pageSize, string? status, EllamDbContext db, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || status is not (null or "Pending" or "Resolved")) return Results.BadRequest();
            var query = from review in db.AdvertisementPartyReviews.AsNoTracking()
                        join ad in db.SourceAdvertisements.AsNoTracking() on review.AdvertisementId equals ad.Id
                        join source in db.DiscoverySources.AsNoTracking() on ad.SourceId equals source.Id
                        where status == null || review.Status == status
                        select new { review, ad, source };
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.review.UpdatedAt).ThenBy(x => x.review.Id)
                .Skip((current - 1) * size).Take(size)
                .Select(x => new { x.review.Id, x.review.AdvertisementId, x.review.Status, x.review.Reason, x.review.UpdatedAt,
                    x.ad.Title, x.ad.Url, SourceName = x.source.Name, Phones = x.ad.Phones.OrderBy(p => p.Number).Select(p => p.Number).ToArray() }).ToArrayAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapGet("/candidates", async (string? kind, string? search, int? page, EllamDbContext db, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var current = page ?? 1; const int size = 10;
            if (kind is not ("Person" or "Business") || current is < 1 or > 1000000 || (search?.Length ?? 0) > 150) return Results.BadRequest();
            var term = search?.Trim() ?? "";
            if (kind == "Person")
            {
                var query = db.Contacts.AsNoTracking().Where(x => term == "" || x.Name.Contains(term) || x.BusinessPhone.Contains(term));
                var total = await query.CountAsync(ct);
                var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
                    .Select(x => new { x.Id, x.Name, Phone = x.BusinessPhone }).ToArrayAsync(ct);
                return Results.Ok(new { items, total, page = current, pageSize = size });
            }
            else
            {
                var query = db.Organizations.AsNoTracking().Where(x => x.MergedIntoOrganizationId == null && (term == "" || x.Name.Contains(term) || x.BusinessPhone.Contains(term)));
                var total = await query.CountAsync(ct);
                var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
                    .Select(x => new { x.Id, x.Name, Phone = x.BusinessPhone }).ToArrayAsync(ct);
                return Results.Ok(new { items, total, page = current, pageSize = size });
            }
        });
        group.MapPost("/{id:guid}/resolve", async (Guid id, ReviewResolutionInput input, EllamDbContext db, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            if (!input.Confirmed || input.Action is not ("Dismiss" or "Person" or "Business") ||
                (input.Action == "Dismiss" ? input.PartyId is not null : !input.PartyId.HasValue || input.PartyId.Value == Guid.Empty))
                return Results.BadRequest(new { error = "تصمیم و تأیید آن الزامی است." });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var reference = await db.AdvertisementPartyReviews.AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.AdvertisementId).SingleOrDefaultAsync(ct);
            if (reference is null) return Results.NotFound();
            var ad = await db.SourceAdvertisements.FromSqlInterpolated($"SELECT * FROM [SourceAdvertisements] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={reference.Value}").SingleOrDefaultAsync(ct);
            var review = await db.AdvertisementPartyReviews.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (ad is null || review is null) return Results.NotFound();
            if (review.Status != "Pending") return Results.Conflict(new { error = "این مورد قبلاً تعیین تکلیف شده است." });
            if (input.Action != "Dismiss")
            {
                if (await db.AdvertisementPartyLinks.AnyAsync(x => x.AdvertisementId == ad.Id, ct)) return Results.Conflict(new { error = "برای این آگهی پیوند قبلی وجود دارد؛ بررسی دستی لازم است." });
                if (!await db.DiscoverySources.AnyAsync(x => x.Id == ad.SourceId && x.Status == SourceReviewStatus.Approved, ct)) return Results.Conflict(new { error = "منبع فعال و تأییدشده نیست." });
                var exists = input.Action == "Person" ? await db.Contacts.AnyAsync(x => x.Id == input.PartyId, ct) : await db.Organizations.AnyAsync(x => x.Id == input.PartyId && x.MergedIntoOrganizationId == null, ct);
                if (!exists) return Results.BadRequest(new { error = "مخاطب یا کسب‌وکار انتخاب‌شده پیدا نشد." });
                db.AdvertisementPartyLinks.Add(new AdvertisementPartyLink { AdvertisementId = ad.Id, ContactId = input.Action == "Person" ? input.PartyId : null,
                    OrganizationId = input.Action == "Business" ? input.PartyId : null, EvidenceValue = "operator-reviewed" });
            }
            review.Status = "Resolved"; review.UpdatedAt = DateTimeOffset.UtcNow;
            db.AccountAuditEvents.Add(new AccountAuditEvent { ActorId = actor, TargetUserId = actor, Action = "AdvertisementReviewResolved", Detail = $"{id:D}:{input.Action}:{input.PartyId}" });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { status = "Resolved" });
        });
    }
}

public sealed record ReviewResolutionInput(string? Action, Guid? PartyId, bool Confirmed);
