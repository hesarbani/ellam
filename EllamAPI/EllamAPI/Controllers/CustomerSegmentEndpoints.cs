using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record CustomerSegmentInput(string? Name, string? Description, Guid? ProductId, Guid? CategoryId, string? Province, string? City, string? PartyType, int? Revision, Guid[]? CategoryIds = null, string[]? Provinces = null, string[]? Cities = null);

public static class CustomerSegmentEndpoints
{
    public static void MapCustomerSegmentEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/customer-segments").RequireAuthorization();
        group.MapGet("/", async (int? page, int? pageSize, string? search, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1; var size = pageSize ?? 20; var term = search?.Trim() ?? "";
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || term.Length > 150) return Results.BadRequest();
            var query = db.CustomerSegments.AsNoTracking().Where(x => term == "" || x.Name.Contains(term) || x.Description.Contains(term));
            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size).ToListAsync(ct);
            var result = items.Select(x => new { x.Id, x.Name, x.Description, x.ProductId, x.CategoryId, categoryIds = ReadIds(x.CategoryIdsJson, x.CategoryId), x.Province, x.City, provinces = ReadStrings(x.ProvincesJson, x.Province), cities = ReadStrings(x.CitiesJson, x.City), x.PartyType, x.Status, x.Revision, x.UpdatedAt });
            return Results.Ok(new { items = result, total, page = current, pageSize = size });
        });
        group.MapGet("/options", async (EllamDbContext db, CancellationToken ct) => Results.Ok(await db.WorkspaceGeographyOptions.AsNoTracking().OrderBy(x => x.Province).ThenBy(x => x.City).Select(x => new { x.Id, x.Province, x.City }).ToListAsync(ct)));
        group.MapGet("/{id:guid}/organizations", async (Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest();
            var segment = await db.CustomerSegments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (segment is null) return Results.NotFound();
            var categories = ReadIds(segment.CategoryIdsJson, segment.CategoryId);
            var provinces = ReadStrings(segment.ProvincesJson, segment.Province);
            var cities = ReadStrings(segment.CitiesJson, segment.City);
            var query = db.Organizations.AsNoTracking().Where(x => x.MergedIntoOrganizationId == null);
            if (categories.Length > 0) query = query.Where(x => x.CategoryId.HasValue && categories.Contains(x.CategoryId.Value));
            if (provinces.Length > 0) query = query.Where(x => provinces.Contains(x.Province));
            if (cities.Length > 0) query = query.Where(x => cities.Contains(x.City));
            if (segment.PartyType != "") query = query.Where(x => x.PartyType == segment.PartyType);
            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(x => x.Name).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
                .Select(x => new { x.Id, x.Name, x.Category, x.City, x.Province, x.PartyType, x.BusinessPhone, x.SourceUrl, x.SourceObservedAt }).ToListAsync(ct);
            return Results.Ok(new { items, total, page = current, pageSize = size });
        });
        group.MapPost("/", async (CustomerSegmentInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) =>
        {
            if (!Valid(input, creating: true, out var error)) return Results.BadRequest(new { error });
            if (await ReferenceError(input, db, ct) is { } referenceError) return Results.BadRequest(new { error = referenceError });
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            var item = new CustomerSegment(); Apply(item, input, actor); db.CustomerSegments.Add(item);
            await db.SaveChangesAsync(ct); return Results.Ok(item);
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPut("/{id:guid}", async (Guid id, CustomerSegmentInput input, ClaimsPrincipal user, EllamDbContext db, CancellationToken ct) =>
        {
            if (!Valid(input, creating: false, out var error)) return Results.BadRequest(new { error });
            if (await ReferenceError(input, db, ct) is { } referenceError) return Results.BadRequest(new { error = referenceError });
            var item = await db.CustomerSegments.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return Results.NotFound();
            if (item.Revision != input.Revision || item.Status == "Archived") return Results.Conflict(new { error = "بخش تغییر کرده یا بایگانی شده است؛ دوباره بارگذاری کنید." });
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actor)) return Results.Unauthorized();
            Apply(item, input, actor); item.Revision++; item.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); return Results.Ok(item); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "بخش هم‌زمان تغییر کرده است؛ دوباره بارگذاری کنید." }); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPost("/{id:guid}/archive", async (Guid id, int revision, EllamDbContext db, CancellationToken ct) =>
        {
            if (revision < 1) return Results.BadRequest();
            var item = await db.CustomerSegments.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return Results.NotFound();
            if (item.Revision != revision) return Results.Conflict();
            item.Status = "Archived"; item.Revision++; item.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); return Results.Ok(new { item.Id, item.Status, item.Revision }); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }

    private static bool Valid(CustomerSegmentInput input, bool creating, out string error)
    {
        error = "نام و فیلترهای بخش مشتری معتبر نیستند.";
        var categories = input.CategoryIds ?? (input.CategoryId.HasValue ? [input.CategoryId.Value] : []);
        var provinces = input.Provinces ?? (string.IsNullOrWhiteSpace(input.Province) ? [] : [input.Province.Trim()]);
        var cities = input.Cities ?? (string.IsNullOrWhiteSpace(input.City) ? [] : [input.City.Trim()]);
        var jsonWithinLimits = System.Text.Json.JsonSerializer.Serialize(categories).Length <= 8000 && System.Text.Json.JsonSerializer.Serialize(provinces).Length <= 4000 && System.Text.Json.JsonSerializer.Serialize(cities).Length <= 4000;
        return !string.IsNullOrWhiteSpace(input.Name) && input.Name.Trim().Length <= 150 &&
            (input.Description?.Length ?? 0) <= 1000 && (input.Province?.Length ?? 0) <= 100 &&
            (input.City?.Length ?? 0) <= 100 && (input.PartyType?.Length ?? 0) <= 60 &&
            categories.Length <= 100 && categories.Distinct().Count() == categories.Length && provinces.Length <= 31 && provinces.All(x => x.Length is > 0 and <= 100) && cities.Length <= 2000 && cities.All(x => x.Length is > 0 and <= 100) && jsonWithinLimits && (input.PartyType is null or "" or "Natural" or "Legal") &&
            (creating ? input.Revision is null : input.Revision is > 0);
    }
    private static async Task<string?> ReferenceError(CustomerSegmentInput input, EllamDbContext db, CancellationToken ct)
    {
        if (input.ProductId is { } productId && !await db.Products.AnyAsync(x => x.Id == productId, ct)) return "محصول انتخاب‌شده وجود ندارد.";
        var categories = input.CategoryIds ?? (input.CategoryId.HasValue ? [input.CategoryId.Value] : []);
        foreach (var categoryId in categories.Distinct()) if (!await db.BusinessCategories.AnyAsync(x => x.Id == categoryId, ct)) return "یک یا چند دستهٔ انتخاب‌شده وجود ندارند.";
        var provinces = input.Provinces ?? (string.IsNullOrWhiteSpace(input.Province) ? [] : [input.Province.Trim()]);
        var cities = input.Cities ?? (string.IsNullOrWhiteSpace(input.City) ? [] : [input.City.Trim()]);
        var geography = await db.WorkspaceGeographyOptions.AsNoTracking().Select(x => new { x.Province, x.City }).ToListAsync(ct);
        var configuredProvinces = geography.Where(x => string.IsNullOrWhiteSpace(x.City)).Select(x => x.Province.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var province in provinces.Distinct(StringComparer.Ordinal)) if (!configuredProvinces.Contains(province.Trim())) return "استان انتخاب‌شده در فهرست تنظیمات وجود ندارد.";
        var configuredCities = geography.Where(x => !string.IsNullOrWhiteSpace(x.City)).Select(x => (Province: x.Province.Trim(), City: x.City.Trim())).ToHashSet();
        foreach (var city in cities.Distinct(StringComparer.Ordinal))
        {
            var found = provinces.Length == 0 ? configuredCities.Any(x => x.City == city.Trim()) : provinces.Any(province => configuredCities.Contains((province.Trim(), city.Trim())));
            if (!found) return "شهر انتخاب‌شده در فهرست تنظیماتِ استان‌های انتخاب‌شده وجود ندارد.";
        }
        return null;
    }
    private static void Apply(CustomerSegment item, CustomerSegmentInput input, string actor)
    {
        item.Name = input.Name!.Trim(); item.Description = input.Description?.Trim() ?? "";
        var categories = (input.CategoryIds ?? (input.CategoryId.HasValue ? [input.CategoryId.Value] : [])).Distinct().ToArray();
        var provinces = (input.Provinces ?? (string.IsNullOrWhiteSpace(input.Province) ? [] : [input.Province.Trim()])).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var cities = (input.Cities ?? (string.IsNullOrWhiteSpace(input.City) ? [] : [input.City.Trim()])).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        item.ProductId = input.ProductId; item.CategoryId = categories.Length > 0 ? categories[0] : null;
        item.CategoryIdsJson = System.Text.Json.JsonSerializer.Serialize(categories);
        item.Province = provinces.FirstOrDefault() ?? ""; item.City = cities.FirstOrDefault() ?? "";
        item.ProvincesJson = System.Text.Json.JsonSerializer.Serialize(provinces); item.CitiesJson = System.Text.Json.JsonSerializer.Serialize(cities);
        item.PartyType = input.PartyType?.Trim() ?? ""; item.UpdatedBy = actor;
    }
    internal static Guid[] ReadIds(string json, Guid? legacy) { try { var values = System.Text.Json.JsonSerializer.Deserialize<Guid[]>(json) ?? []; return values.Length > 0 ? values : legacy is { } id ? [id] : []; } catch (System.Text.Json.JsonException) { return legacy is { } id ? [id] : []; } }
    internal static string[] ReadStrings(string json, string legacy) { try { var values = System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? []; return values.Length > 0 ? values : string.IsNullOrWhiteSpace(legacy) ? [] : [legacy]; } catch (System.Text.Json.JsonException) { return string.IsNullOrWhiteSpace(legacy) ? [] : [legacy]; } }
}
