using Application;
namespace EllamAPI;

public static class PagedListEndpoints
{
    public static void MapPagedListEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/lists/{resource}", async (string resource, int? page, int? pageSize, string? search, Guid? categoryId, Guid? sourceId, string? province, string? city, DateOnly? fromDate, DateOnly? toDate, IPagedLists lists, CancellationToken ct) => {
            var current = page ?? 1;
            var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150)
                return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            if ((province?.Length ?? 0) > 100 || (city?.Length ?? 0) > 100 || fromDate > toDate || toDate == DateOnly.MaxValue)
                return Results.BadRequest(new { error = "محدوده تاریخ یا فیلتر مکان معتبر نیست." });
            if (resource == "organizations")
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById("Iran Standard Time");
                DateTimeOffset Boundary(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
                var filtered = await lists.Organizations(current, size, search?.Trim() ?? "", categoryId, sourceId, province, city, fromDate.HasValue ? Boundary(fromDate.Value) : null, toDate.HasValue ? Boundary(toDate.Value.AddDays(1)) : null, ct);
                return Results.Ok(filtered);
            }
            var result = await lists.Get(resource, current, size, search?.Trim() ?? "", ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }).RequireAuthorization();
    }
}
