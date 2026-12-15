using Application;
using Domain;
using System.Security.Claims;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Data;
namespace EllamAPI;
public static class DiscoverySourceEndpoints
{
    public static void MapDiscoverySourceEndpoints(this WebApplication app)
    {
        var sources = app.MapGroup("/api/v1/sources").RequireAuthorization();
        sources.MapGet("/", async (DiscoverySourceQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        sources.MapGet("/{id:guid}", async (Guid id, DiscoverySourceQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        sources.MapPost("/", async (DiscoverySourceInput input, DiscoverySourceCommands commands, CancellationToken ct) => { if (DiscoverySourceCommands.Validate(input) is { } error) return Results.BadRequest(new { error }); try { return Results.Ok(await commands.Create(input, ct)); } catch (DuplicateDiscoverySourceException) { return Results.Conflict(new { error = "این سایت قبلاً به‌عنوان منبع اطلاعاتی ثبت شده است." }); } }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        sources.MapPut("/{id:guid}", async (Guid id, DiscoverySourceInput input, DiscoverySourceCommands commands, CancellationToken ct) => { if (DiscoverySourceCommands.Validate(input) is { } error) return Results.BadRequest(new { error }); if (input.Revision is null or < 1) return Results.BadRequest(new { error = "نسخه منبع معتبر نیست." }); try { return await commands.Update(id, input, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "منبع پیدا نشد یا نسخه آن تغییر کرده است؛ اطلاعات را دوباره دریافت کنید." }); } catch (DuplicateDiscoverySourceException) { return Results.Conflict(new { error = "این سایت قبلاً به‌عنوان منبع اطلاعاتی ثبت شده است." }); } }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        sources.MapDelete("/{id:guid}", async (Guid id, int? revision, DiscoverySourceCommands commands, CancellationToken ct) => revision is null or < 1 ? Results.BadRequest(new { error = "نسخه منبع معتبر نیست." }) : await commands.Delete(id, revision.Value, ct) ? Results.NoContent() : Results.Conflict(new { error = "منبع پیدا نشد، تغییر کرده یا قابل حذف نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        sources.MapPost("/{id:guid}/approve-access", async (Guid id, SourceReviewRequest request, ClaimsPrincipal principal, DiscoverySourceCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.Approve(id, request.Revision, request.Evidence, request.TermsReviewed, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        sources.MapPost("/{id:guid}/suspend", async (Guid id, SourceRevisionRequest request, ClaimsPrincipal principal, DiscoverySourceCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.Suspend(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        sources.MapPost("/{id:guid}/preview", async (Guid id, SourcePreviewRequest request, DiscoverySourceQueries queries, EllamDbContext db, IDiscoveryPreview preview, CancellationToken ct) => {
            var source = await queries.Find(id, ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "دسترسی به منبع تأیید نشده است." });
            if (!await SourceAccessGuard.IsPublic(db, id, ct)) return SourceAccessGuard.NotReady();
            if (string.IsNullOrWhiteSpace(request.Url) || request.Url.Length > 1000 || !Uri.TryCreate(request.Url, UriKind.Absolute, out var target) || !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var basis) || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || !string.IsNullOrEmpty(target.UserInfo) || !string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "نشانی باید HTTPS و متعلق به منبع تأییدشده باشد." });
            var root = basis.AbsolutePath.TrimEnd('/'); var path = target.AbsolutePath;
            if (path.Contains("%2f", StringComparison.OrdinalIgnoreCase) || path.Contains("%5c", StringComparison.OrdinalIgnoreCase) || path.Contains("%25", StringComparison.OrdinalIgnoreCase) || (root.Length > 0 && !string.Equals(path, root, StringComparison.Ordinal) && !path.StartsWith(root + "/", StringComparison.Ordinal))) return Results.BadRequest(new { error = "نشانی خارج از محدوده مسیر تأییدشده است." });
            try { var observation = await preview.Fetch(target.AbsoluteUri, basis.IdnHost, ct); var current = await queries.Find(id, ct); if (current is null || current.Status != SourceReviewStatus.Approved || current.Revision != source.Revision) return Results.Conflict(new { error = "وضعیت منبع هنگام دریافت تغییر کرده است." }); return Results.Ok(observation); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (DiscoveryPreviewException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException) { return Results.Problem("دریافت امن منبع ممکن نشد؛ تأیید دسترسی، وضعیت Python و شرایط منبع را بررسی کنید.", statusCode: 503); }
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        sources.MapPost("/{id:guid}/discoveries", async (Guid id, DiscoverySaveRequest request, EllamDbContext db, CancellationToken ct) => {
            if (string.IsNullOrWhiteSpace(request.Url) || request.Url.Length > 1000 || !Uri.TryCreate(request.Url, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || !string.IsNullOrEmpty(target.UserInfo)) return Results.BadRequest(new { error = "نشانی صفحه معتبر نیست." });
            var builder = new UriBuilder(target) { Fragment = "" };
            var canonical = builder.Uri.AbsoluteUri;
            if (canonical.Length > 1000) return Results.BadRequest(new { error = "نشانی صفحه بیش از حد طولانی است." });
            var input = new OrganizationInput(request.Name, null, request.City, request.Phone, canonical, request.CategoryId, request.PartyType, request.Website, request.Email, request.Address, request.Latitude, request.Longitude, request.ImageUrl, request.Description);
            if (CatalogCommands.Validate(input) is { } error) return Results.BadRequest(new { error });
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try {
            var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (source is null) return Results.NotFound();
            if (source.Status != SourceReviewStatus.Approved) return Results.Conflict(new { error = "دسترسی به منبع تأیید نشده است." });
            if (!Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var basis) || !string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "نشانی متعلق به این منبع نیست." });
            var root = basis.AbsolutePath.TrimEnd('/'); var path = target.AbsolutePath;
            if (path.Contains("%2f", StringComparison.OrdinalIgnoreCase) || path.Contains("%5c", StringComparison.OrdinalIgnoreCase) || path.Contains("%25", StringComparison.OrdinalIgnoreCase) || (root.Length > 0 && !string.Equals(path, root, StringComparison.Ordinal) && !path.StartsWith(root + "/", StringComparison.Ordinal))) return Results.BadRequest(new { error = "نشانی خارج از محدوده منبع است." });
            if (request.CategoryId is { } categoryId && !await db.BusinessCategories.AnyAsync(x => x.Id == categoryId, ct)) return Results.BadRequest(new { error = "دسته‌بندی یافت نشد." });
            var existing = await db.Organizations.FirstOrDefaultAsync(x => x.SourceId == id && x.SourceUrl == canonical && x.MergedIntoOrganizationId == null, ct);
            if (existing is not null) { await transaction.CommitAsync(ct); return Results.Ok(new { organization = existing, created = false }); }
            var item = new Organization { Name = request.Name.Trim(), City = request.City?.Trim() ?? "", BusinessPhone = request.Phone?.Trim() ?? "", SourceUrl = canonical, SourceId = id, SourceObservedAt = DateTimeOffset.UtcNow, CategoryId = request.CategoryId, PartyType = request.PartyType, Website = request.Website?.Trim(), Email = request.Email?.Trim(), Address = request.Address?.Trim(), Latitude = request.Latitude, Longitude = request.Longitude, ImageUrl = request.ImageUrl?.Trim(), Description = request.Description?.Trim() };
            db.Organizations.Add(item);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new { organization = item, created = true });
            }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 }) { return Results.Conflict(new { error = "این صفحه هم‌زمان ثبت شده است؛ دوباره تلاش کنید." }); }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 1205) { return Results.Conflict(new { error = "ثبت هم‌زمان با عملیات دیگری تداخل داشت؛ دوباره تلاش کنید." }); }
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
    }
}
public sealed record SourceReviewRequest(int Revision, string Evidence, bool TermsReviewed);
public sealed record SourceRevisionRequest(int Revision);
public sealed record SourcePreviewRequest(string Url);
public sealed record DiscoverySaveRequest(string Url, string Name, string? City, string? Phone, Guid? CategoryId, string? PartyType, string? Website, string? Email, string? Address, double? Latitude, double? Longitude, string? ImageUrl, string? Description);
