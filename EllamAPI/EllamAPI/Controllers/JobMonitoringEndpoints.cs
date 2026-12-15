using Application;
using System.Security.Claims;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
namespace EllamAPI;

public sealed record JobReviewRequest(string Action);

public static class JobMonitoringEndpoints
{
    public static void MapJobMonitoringEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/jobs", async (int? page, int? pageSize, string? search, bool? errorsOnly, IJobMonitoring monitoring, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            return Results.Ok(await monitoring.List(current, size, search?.Trim() ?? "", errorsOnly ?? false, ct));
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Technical));
        app.MapGet("/api/v1/jobs/{id:guid}/reviews", async (Guid id, int? page, int? pageSize, IJobReviews reviews, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." });
            return Results.Ok(await reviews.ListAsync(id, current, size, ct));
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Technical));
        app.MapPost("/api/v1/jobs/{id:guid}/reviews", async (Guid id, JobReviewRequest request, HttpContext context, EllamDbContext db, IJobReviews reviews, CancellationToken ct) => {
            if (!JobReviewActions.IsValid(request.Action)) return Results.BadRequest(new { error = "نوع بررسی معتبر نیست." });
            var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await UserManagementEndpoints.LockAccountsAsync(db, ct);
            if (!await UserManagementEndpoints.IsActiveOwnerSessionAsync(db, actor, context.User, ct)) return Results.Forbid();
            if (!await reviews.AppendAsync(id, actor, request.Action, ct)) return Results.Conflict(new { error = "کار وجود ندارد یا در وضعیت قابل بررسی نیست." });
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner));
    }
}
