using System.Security.Cryptography;

namespace EllamAPI;

public static class SourceAccessEndpoints
{
    public static void MapSourceAccessEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/sources/{sourceId:guid}/access")
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapGet("/", async (Guid sourceId, SourceAccessStore store, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            return await store.GetViewAsync(sourceId, ct) is { } view ? Results.Ok(view) : Results.NotFound();
        });
        group.MapPut("/", async (Guid sourceId, SourceAccessInput input, SourceAccessStore store, HttpContext context, CancellationToken ct) => {
            context.Response.Headers.CacheControl = "no-store";
            try { return await store.SaveAsync(sourceId, input, ct) is { } view ? Results.Ok(view) : Results.NotFound(); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or InvalidOperationException)
            { return Results.Problem("ذخیره امن تنظیمات ممکن نیست؛ حساب سرویس ویندوز و نشانی منبع را بررسی کنید.", statusCode: 503); }
        });
    }
}
