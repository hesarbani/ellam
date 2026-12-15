using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record OrganizationPhoneResponse(string Number, string Origin, string? SourceUrl, DateTimeOffset? ObservedAt);

public static class OrganizationPhoneEndpoints
{
    public static async Task<IResult> List(Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct)
    {
        var organization = await db.Organizations.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.BusinessPhone }).SingleOrDefaultAsync(ct);
        if (organization is null) return Results.NotFound();
        var query = db.OrganizationPhones.AsNoTracking().Where(x => x.OrganizationId == id);
        var normalized = OrganizationPhoneObservations.Normalize(organization.BusinessPhone);
        var hasLegacy = !string.IsNullOrWhiteSpace(organization.BusinessPhone) && (normalized is null || !await query.AnyAsync(x => x.Number == normalized, ct));
        var p = Math.Clamp(page ?? 1, 1, 1_000_000); var size = Math.Clamp(pageSize ?? 10, 1, 50);
        var total = await query.CountAsync(ct) + (hasLegacy ? 1 : 0);
        var offset = (p - 1) * size;
        var items = new List<OrganizationPhoneResponse>();
        if (hasLegacy && offset == 0) items.Add(new(organization.BusinessPhone, "Legacy", null, null));
        var skip = Math.Max(0, offset - (hasLegacy ? 1 : 0));
        var take = size - items.Count;
        if (take > 0) items.AddRange(await query.OrderBy(x => x.Number).Skip(skip).Take(take).Select(x => new OrganizationPhoneResponse(x.Number, "Discovered", x.SourceUrl, x.LastObservedAt)).ToListAsync(ct));
        return Results.Ok(new { items, total, page = p, pageSize = size });
    }
}
