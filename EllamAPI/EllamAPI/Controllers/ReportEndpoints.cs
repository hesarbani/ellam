using Application;
namespace EllamAPI;

public static class ReportEndpoints
{
    public static void MapReportEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/reports/overview", async (IDashboardQuery queries, CancellationToken ct) => Results.Ok(await queries.Get(ct))).RequireAuthorization();
        app.MapGet("/api/v1/reports/sales", async (DateOnly? from, DateOnly? to, IDashboardQuery queries, CancellationToken ct) => !ValidPeriod(from, to) ? Results.BadRequest(new { error = "بازهٔ گزارش معتبر نیست؛ شروع باید پیش از پایان باشد و بازه حداکثر ده سال باشد." }) : Results.Ok(await queries.GetSales(from, to, ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Analyst, AppRoles.Auditor));
        app.MapGet("/api/v1/reports/channels", async (IDashboardQuery queries, CancellationToken ct) => Results.Ok(await queries.GetChannels(ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Analyst, AppRoles.Auditor));
        app.MapGet("/api/v1/reports/costs", async (DateOnly? from, DateOnly? to, IDashboardQuery queries, CancellationToken ct) => !ValidPeriod(from, to) ? Results.BadRequest(new { error = "بازهٔ گزارش معتبر نیست؛ شروع باید پیش از پایان باشد و بازه حداکثر ده سال باشد." }) : Results.Ok(await queries.GetCosts(from, to, ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Analyst, AppRoles.Auditor));
        app.MapGet("/api/v1/audit/events", async (IAuditQuery queries, CancellationToken ct) => Results.Ok(await queries.List(ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Auditor));
        app.MapGet("/api/v1/audit/sources/{id:guid}", async (Guid id, int? page, int? pageSize, IAuditQuery queries, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." });
            return Results.Ok(await queries.SourcePage(id, current, size, ct));
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Auditor));
        app.MapGet("/api/v1/audit/events/paged", async (int? page, int? pageSize, string? search, IAuditQuery queries, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            return Results.Ok(await queries.Page(current, size, search?.Trim() ?? "", ct));
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Auditor));
    }

    private static bool ValidPeriod(DateOnly? from, DateOnly? to) => !(from.HasValue && to.HasValue && from.Value > to.Value) && !(from.HasValue && to.HasValue && to.Value.DayNumber - from.Value.DayNumber > 3660);
}
