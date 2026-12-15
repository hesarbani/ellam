using Application;
using Domain;
using System.Security.Claims;
namespace EllamAPI;

public static class ContactPermissionEndpoints
{
    public static void MapContactPermissionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/contacts/{contactId:guid}/permissions").RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Auditor));
        group.MapGet("/", async (Guid contactId, HttpResponse response, ContactPermissionService service, CancellationToken ct) => {
            response.Headers["Deprecation"] = "true";
            response.Headers["Warning"] = "299 - \"Legacy endpoint returns at most 200 records; use /paged\"";
            return Results.Ok((await service.List(contactId, 1, 200, ct)).Items);
        });
        group.MapGet("/paged", async (Guid contactId, int? page, int? pageSize, ContactPermissionService service, CancellationToken ct) => {
            var current = page ?? 1; var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." });
            return Results.Ok(await service.List(contactId, current, size, ct));
        });
        // This is an observation only: consent can change immediately after this request.
        // It neither enqueues a job nor authorizes a later delivery.
        group.MapGet("/consent-preview", async (Guid contactId, PermissionChannel channel, string? purpose, IContactConsentEvaluator evaluator, CancellationToken ct) => {
            var result = await evaluator.Evaluate(contactId, channel, purpose, ct);
            if (result == ConsentEvaluation.InvalidRequest) return Results.BadRequest(new { error = "کانال یا هدف معتبر نیست." });
            if (result == ConsentEvaluation.ContactMissing) return Results.NotFound();
            return Results.Ok(new { result, isPointInTime = true, authorizesEnqueueOrDelivery = false });
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPost("/", async (Guid contactId, ContactPermissionInput input, ClaimsPrincipal principal, ContactPermissionService service, CancellationToken ct) => {
            var actorId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actorId)) return Results.Unauthorized();
            var result = await service.Record(contactId, input, actorId, ct);
            return result.Item is null ? Results.BadRequest(new { error = result.Error }) : Results.Ok(result.Item);
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
