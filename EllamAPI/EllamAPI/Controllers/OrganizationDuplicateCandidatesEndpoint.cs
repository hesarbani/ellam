using EllamAPI.BackgroundJobs;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace EllamAPI;

// Shared numbers identify review candidates, never proof that two businesses
// are the same. Merging requires an explicit, audited administrator action.
public static class OrganizationDuplicateCandidatesEndpoint
{
    public sealed record MergeInput(Guid KeepOrganizationId, int KeepRevision, int MergeRevision, string Confirmation);

    public static void MapMerge(this WebApplication app)
    {
        app.MapPost("/api/v1/organizations/{id:guid}/merge", Merge);
    }

    public static async Task<IResult> Merge(Guid id, MergeInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct)
    {
            if (input.Confirmation != "ادغام کسب‌وکارها" || input.KeepOrganizationId == id || input.KeepRevision < 1 || input.MergeRevision < 1)
                return Results.BadRequest(new { error = "برای ادغام، شناسه‌ها، نسخه‌ها و عبارت تأیید معتبر لازم است." });
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var ids = new[] { id, input.KeepOrganizationId }.OrderBy(x => x).ToArray();
            var rows = await db.Organizations.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ToListAsync(ct);
            if (rows.Count != 2) return Results.NotFound();
            var source = rows.Single(x => x.Id == id);
            var target = rows.Single(x => x.Id == input.KeepOrganizationId);
            if (source.Revision != input.MergeRevision || target.Revision != input.KeepRevision)
                return Results.Conflict(new { error = "اطلاعات کسب‌وکار هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید." });
            if (source.Revision == int.MaxValue || target.Revision == int.MaxValue) return Results.Conflict();

            // Preserve target's non-empty values. Move records and provenance; never discard consent history.
            foreach (var contact in await db.Contacts.Where(x => x.OrganizationId == id).ToListAsync(ct)) contact.OrganizationId = target.Id;
            foreach (var opportunity in await db.Opportunities.Where(x => x.OrganizationId == id).ToListAsync(ct)) opportunity.OrganizationId = target.Id;
            foreach (var link in await db.AdvertisementPartyLinks.Where(x => x.OrganizationId == id).ToListAsync(ct)) link.OrganizationId = target.Id;
            var phones = await db.OrganizationPhones.Where(x => x.OrganizationId == id).ToListAsync(ct);
            foreach (var phone in phones)
            {
                var existing = await db.OrganizationPhones.FirstOrDefaultAsync(x => x.OrganizationId == target.Id && x.Number == phone.Number, ct);
                if (existing is null) phone.OrganizationId = target.Id;
                else { existing.FirstObservedAt = existing.FirstObservedAt < phone.FirstObservedAt ? existing.FirstObservedAt : phone.FirstObservedAt; existing.LastObservedAt = existing.LastObservedAt > phone.LastObservedAt ? existing.LastObservedAt : phone.LastObservedAt; }
            }
            if (string.IsNullOrWhiteSpace(target.BusinessPhone)) target.BusinessPhone = source.BusinessPhone;
            if (string.IsNullOrWhiteSpace(target.Website)) target.Website = source.Website;
            if (string.IsNullOrWhiteSpace(target.Email)) target.Email = source.Email;
            if (string.IsNullOrWhiteSpace(target.Address)) target.Address = source.Address;
            if (string.IsNullOrWhiteSpace(target.Description)) target.Description = source.Description;
            if (string.IsNullOrWhiteSpace(target.Category)) target.Category = source.Category;
            if (target.CategoryId is null) target.CategoryId = source.CategoryId;
            if (string.IsNullOrWhiteSpace(target.City)) target.City = source.City;
            if (string.IsNullOrWhiteSpace(target.Province)) target.Province = source.Province;
            if (target.Latitude is null) target.Latitude = source.Latitude;
            if (target.Longitude is null) target.Longitude = source.Longitude;
            if (target.SourceId is null) target.SourceId = source.SourceId;
            if (target.SourceObservedAt is null || source.SourceObservedAt > target.SourceObservedAt) target.SourceObservedAt = source.SourceObservedAt;
            if (string.IsNullOrWhiteSpace(target.SourceUrl)) target.SourceUrl = source.SourceUrl;
            target.Revision++; source.Revision++;
            source.MergedIntoOrganizationId = target.Id;
            db.AccountAuditEvents.Add(new AccountAuditEvent { ActorId = actor, TargetUserId = actor, Action = "OrganizationMerged", Detail = $"{id:D}->{target.Id:D}" });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "اطلاعات کسب‌وکار هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید." }); }
            await tx.CommitAsync(ct);
            return Results.Ok(new { keptOrganizationId = target.Id, archivedOrganizationId = source.Id, revision = target.Revision });
    }

    public static async Task<IResult> List(Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct)
    {
        var target = await db.Organizations.AsNoTracking().Where(x => x.Id == id && x.MergedIntoOrganizationId == null).Select(x => new { x.BusinessPhone, x.Revision }).SingleOrDefaultAsync(ct);
        if (target is null) return Results.NotFound();
        var numbers = await db.OrganizationPhones.AsNoTracking().Where(x => x.OrganizationId == id).Select(x => x.Number).Distinct().ToListAsync(ct);
        var legacy = OrganizationPhoneObservations.Normalize(target.BusinessPhone);
        if (legacy is not null && !numbers.Contains(legacy, StringComparer.Ordinal)) numbers.Add(legacy);
        var p = Math.Clamp(page ?? 1, 1, 1_000_000);
        var size = Math.Clamp(pageSize ?? 10, 1, 50);
        if (numbers.Count == 0) return Results.Ok(new { items = Array.Empty<object>(), total = 0, page = p, pageSize = size, sourceRevision = target.Revision });
        var matchingIds = db.OrganizationPhones.AsNoTracking().Where(x => numbers.Contains(x.Number)).Select(x => x.OrganizationId);
        var query = db.Organizations.AsNoTracking().Where(x => x.Id != id && x.MergedIntoOrganizationId == null && (matchingIds.Contains(x.Id) || numbers.Contains(x.BusinessPhone)));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((p - 1) * size).Take(size)
            .Select(x => new { x.Id, x.Name, x.SourceId, x.SourceUrl, x.BusinessPhone, x.City, x.Revision }).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var matches = await db.OrganizationPhones.AsNoTracking().Where(x => ids.Contains(x.OrganizationId) && numbers.Contains(x.Number))
            .Select(x => new { x.OrganizationId, x.Number }).Distinct().ToListAsync(ct);
        var items = rows.Select(x => new { x.Id, x.Name, x.SourceId, x.SourceUrl, x.City, x.Revision,
            sharedPhones = matches.Where(m => m.OrganizationId == x.Id).Select(m => m.Number)
                .Concat(numbers.Contains(x.BusinessPhone, StringComparer.Ordinal) ? [x.BusinessPhone] : Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray() }).ToArray();
        return Results.Ok(new { items, total, page = p, pageSize = size, sourceRevision = target.Revision });
    }
}
