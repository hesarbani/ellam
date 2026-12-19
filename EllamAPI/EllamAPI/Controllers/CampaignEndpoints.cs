using Application;
using System.Security.Claims;
using System.Text.Json;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using EllamAPI.BackgroundJobs;
namespace EllamAPI;

public static class CampaignEndpoints
{
    public static void MapCampaignEndpoints(this WebApplication app)
    {
var campaigns = app.MapGroup("/api/v1/campaigns").RequireAuthorization();
campaigns.MapGet("/", async (CampaignQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
campaigns.MapGet("/{id:guid}", async (Guid id, CampaignQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
campaigns.MapGet("/{id:guid}/preview", async (Guid id, CampaignQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(CampaignCommands.BuildPreview(item)) : Results.NotFound());
campaigns.MapGet("/{id:guid}/reviews", async (Guid id, int? page, int? pageSize, ICampaignReviewHistory history, CancellationToken ct) => { var current = page ?? 1; var size = pageSize ?? 20; if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." }); return Results.Ok(await history.List(id, current, size, ct)); });
CampaignDelivery.Map(campaigns);
campaigns.MapPost("/{id:guid}/submit-review", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.SubmitForReview(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
campaigns.MapPost("/{id:guid}/return-draft", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.ReturnToDraft(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
campaigns.MapPost("/{id:guid}/acknowledge-content-review", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.AcknowledgeContentReview(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
campaigns.MapPost("/", async (CampaignInput input, CampaignCommands commands, EllamDbContext db, CancellationToken ct) =>
{
    if (CampaignCommands.Validate(input) is { } error) return Results.BadRequest(new { error });
    var settings = await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
    if (input.Budget is { } budget && settings?.MaxCampaignBudget is { } cap && budget > cap) return Results.BadRequest(new { error = $"بودجه کمپین از سقف فضای کاری بیشتر است ({settings.CurrencyCode})." });
    var linked = await LinkPublishedProduct(input, db, ct);
    if (linked.Error is not null) return Results.BadRequest(new { error = linked.Error });
    var audience = await LinkActiveAudienceSegment(linked.Input!, db, ct);
    return audience.Error is not null ? Results.BadRequest(new { error = audience.Error }) : Results.Ok(await commands.Create(audience.Input!, ct));
}).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
campaigns.MapPut("/{id:guid}", async (Guid id, CampaignInput input, CampaignCommands commands, EllamDbContext db, CancellationToken ct) =>
{
    if (CampaignCommands.Validate(input) is { } error) return Results.BadRequest(new { error });
    var settings = await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct);
    if (input.Budget is { } budget && settings?.MaxCampaignBudget is { } cap && budget > cap) return Results.BadRequest(new { error = $"بودجه کمپین از سقف فضای کاری بیشتر است ({settings.CurrencyCode})." });
    if (input.Revision is null or < 1) return Results.BadRequest(new { error = "نسخه کمپین معتبر نیست." });
    var linked = await LinkPublishedProduct(input, db, ct);
    if (linked.Error is not null) return Results.BadRequest(new { error = linked.Error });
    var audience = await LinkActiveAudienceSegment(linked.Input!, db, ct);
    if (audience.Error is not null) return Results.BadRequest(new { error = audience.Error });
    var item = await commands.Update(id, audience.Input!, ct);
    return item is not null ? Results.Ok(item) : Results.Conflict(new { error = "کمپین پیدا نشد یا وضعیت و نسخه آن تغییر کرده است؛ اطلاعات را دوباره دریافت کنید." });
}).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
campaigns.MapDelete("/{id:guid}", async (Guid id, int? revision, CampaignCommands commands, CancellationToken ct) => revision is null or < 1 ? Results.BadRequest(new { error = "نسخه کمپین معتبر نیست." }) : await commands.Delete(id, revision.Value, ct) ? Results.NoContent() : Results.Conflict(new { error = "کمپین پیدا نشد، نسخه آن تغییر کرده یا قابل حذف نیست؛ اطلاعات را دوباره دریافت کنید." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));

    }

    private static async Task<(CampaignInput? Input, string? Error)> LinkPublishedProduct(CampaignInput input, EllamDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Product)) return (input with { ProductId = null, ProductUpdatedAt = null }, null);
        var productName = input.Product.Trim();
        var matches = await db.Products.AsNoTracking().Where(x => x.Status == ProductStatus.Active && EF.Functions.Collate(x.Name, "Latin1_General_100_BIN2") == productName && EF.Functions.DataLength(x.Name) == EF.Functions.DataLength(productName)).Take(2).ToListAsync(ct);
        if (matches.Count != 1) return (input with { ProductId = null, ProductUpdatedAt = null }, null);
        return (input with { ProductId = matches[0].Id, ProductUpdatedAt = matches[0].UpdatedAt }, null);
    }

    private static async Task<(CampaignInput? Input, string? Error)> LinkActiveAudienceSegment(CampaignInput input, EllamDbContext db, CancellationToken ct)
    {
        if (input.AudienceSegmentId is not { } segmentId || segmentId == Guid.Empty)
            return (null, "یک گروه هدف فعال را از پیشنهادهای فهرست انتخاب کنید.");
        var segment = await db.CustomerSegments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == segmentId && x.Status == "Active", ct);
        if (segment?.ProductId != null && segment.ProductId != input.ProductId) return (null, "گروه هدف به محصول دیگری مرتبط است.");
        if (segment is null) return (null, "گروه هدف انتخاب‌شده وجود ندارد یا بایگانی شده است؛ فهرست را تازه کنید.");
        return (input with { Audience = segment.Name, AudienceSegmentId = segment.Id }, null);
    }
}

