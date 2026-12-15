using Application;
using System.Security.Claims;
using System.Text.Json;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using EllamAPI.BackgroundJobs;
namespace EllamAPI;
public sealed record SandboxCampaignRequest(string? Confirmation, Guid[]? ContactIds);
public static class CampaignEndpoints
{
    public static void MapCampaignEndpoints(this WebApplication app)
    {
var campaigns = app.MapGroup("/api/v1/campaigns").RequireAuthorization();
campaigns.MapGet("/", async (CampaignQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
campaigns.MapGet("/{id:guid}", async (Guid id, CampaignQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
campaigns.MapGet("/{id:guid}/preview", async (Guid id, CampaignQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(CampaignCommands.BuildPreview(item)) : Results.NotFound());
campaigns.MapGet("/{id:guid}/reviews", async (Guid id, int? page, int? pageSize, ICampaignReviewHistory history, CancellationToken ct) => { var current = page ?? 1; var size = pageSize ?? 20; if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." }); return Results.Ok(await history.List(id, current, size, ct)); });
campaigns.MapGet("/{id:guid}/delivery-status", async (Guid id, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) =>
{
    var current = page ?? 1; var size = pageSize ?? 50;
    if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "پارامتر صفحه‌بندی معتبر نیست." });
    if (!await db.Campaigns.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
    var query = db.CampaignRecipients.AsNoTracking().Where(x => x.CampaignId == id);
    var total = await query.CountAsync(ct);
    var counts = await query.GroupBy(x => x.Status).Select(x => new { status = x.Key, count = x.Count() }).ToListAsync(ct);
    var items = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
        .Select(x => new { x.Id, x.CampaignRevision, x.Status, x.ErrorCode, x.CreatedAt, x.SubmittedAt, x.ProviderReference })
        .ToListAsync(ct);
    return Results.Ok(new { items, counts, total, page = current, pageSize = size, semantics = "SandboxAccepted فقط پذیرش شبیه‌سازی‌شده است و تحویل واقعی را نشان نمی‌دهد." });
}).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Auditor));
campaigns.MapPost("/{id:guid}/submit-review", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.SubmitForReview(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
campaigns.MapPost("/{id:guid}/return-draft", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.ReturnToDraft(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
campaigns.MapPost("/{id:guid}/acknowledge-content-review", async (Guid id, CampaignRevisionRequest request, ClaimsPrincipal principal, CampaignCommands commands, CancellationToken ct) => { var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier); if (string.IsNullOrEmpty(actor)) return Results.Unauthorized(); var result = await commands.AcknowledgeContentReview(id, request.Revision, actor, ct); return result.Item is not null ? Results.Ok(result.Item) : Results.Conflict(new { error = result.Error }); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
campaigns.MapPost("/{id:guid}/sandbox-send", async (Guid id, SandboxCampaignRequest request, ClaimsPrincipal principal, EllamDbContext db, IContactConsentEvaluator consent, IJobQueue queue, CancellationToken ct) =>
{
    var actorId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrWhiteSpace(actorId)) return Results.Unauthorized();
    var operationalSettings = await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new WorkspaceConfiguration();
    if (!operationalSettings.SandboxCampaignsEnabled) return Results.Conflict(new { error = "ارسال آزمایشی کمپین از تنظیمات فضای کاری متوقف شده است." });
    if (request.Confirmation != "SANDBOX_ONLY" || request.ContactIds is null || request.ContactIds.Length is < 1 || request.ContactIds.Length > operationalSettings.MaxSandboxRecipients || request.ContactIds.Any(x => x == Guid.Empty) || request.ContactIds.Distinct().Count() != request.ContactIds.Length)
        return Results.BadRequest(new { error = $"برای اجرای آزمایشی، عبارت تأیید و ۱ تا {operationalSettings.MaxSandboxRecipients} شناسه مخاطب یکتا لازم است." });
    var campaign = await db.Campaigns.SingleOrDefaultAsync(x => x.Id == id, ct);
    if (campaign is null) return Results.NotFound();
    if (campaign.Status != CampaignStatus.Review || campaign.ProviderMode != "sandbox" || campaign.DeliveryChannel != PermissionChannel.Sms || campaign.Purpose.Length is < 1 or > 100 || campaign.ProductId is null || campaign.ProductUpdatedAt is null || string.IsNullOrWhiteSpace(campaign.MessageContent))
        return Results.Conflict(new { error = "کمپین باید نسخه کامل و بازبینی‌شده با محصول منتشرشده، کانال و هدف مشخص داشته باشد." });
    var ack = await db.CampaignEvents.AsNoTracking().Where(x => x.CampaignId == id && x.Revision == campaign.Revision && x.Action == "ContentReviewAcknowledged").OrderByDescending(x => x.OccurredAt).FirstOrDefaultAsync(ct);
    if (ack?.SnapshotJson is null) return Results.Conflict(new { error = "بازبینی محتوای همین نسخه ثبت نشده است." });
    CampaignDraftSnapshot? snap;
    try { snap = JsonSerializer.Deserialize<CampaignDraftSnapshot>(ack.SnapshotJson); } catch (JsonException) { snap = null; }
    var current = new CampaignDraftSnapshot(campaign.Id, campaign.Revision - 1, campaign.Name, campaign.Product, campaign.Audience, campaign.Goal, campaign.Channel, campaign.Budget, campaign.StartsOn, campaign.EndsOn, campaign.ProductId, campaign.Purpose, campaign.DeliveryChannel, campaign.MessageContent, campaign.ProductUpdatedAt, campaign.AudienceSegmentId);
    if (snap is null || snap != current) return Results.Conflict(new { error = "محتوا پس از بازبینی تغییر کرده است؛ بازبینی نسخه فعلی لازم است." });
    var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == campaign.ProductId, ct);
    if (product is null || product.Status != ProductStatus.Active || product.UpdatedAt != campaign.ProductUpdatedAt)
        return Results.Conflict(new { error = "محصول منتشرشده تغییر کرده یا نسخه مورد انتظار کمپین معتبر نیست." });
    var allowed = new List<Guid>();
    foreach (var contactId in request.ContactIds)
        if (await consent.Evaluate(contactId, PermissionChannel.Sms, campaign.Purpose, ct) == ConsentEvaluation.Allowed) allowed.Add(contactId);
    if (allowed.Count == 0) return Results.Conflict(new { error = "هیچ مخاطب دارای رضایت فعال و بدون منع تماس برای این هدف پیدا نشد." });
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var created = 0;
    foreach (var contactId in allowed)
    {
        var key = $"sandbox:{id:N}:{campaign.Revision}:{contactId:N}";
        if (await db.CampaignRecipients.AnyAsync(x => x.IdempotencyKey == key, ct)) continue;
        var row = new CampaignRecipient { CampaignId = id, CampaignRevision = campaign.Revision, ContactId = contactId, ChannelAddress = "sandbox:" + contactId.ToString("N"), Purpose = campaign.Purpose, IdempotencyKey = key };
        db.CampaignRecipients.Add(row);
        await db.SaveChangesAsync(ct);
        db.CampaignRecipientEvents.Add(new CampaignRecipientEvent { RecipientId = row.Id, Action = "Queued", ActorId = actorId });
        await queue.EnqueueAsync(CampaignSandboxDeliveryHandler.Kind, key, row.Id.ToString("D"), DateTimeOffset.UtcNow, ct);
        created++;
    }
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return Results.Accepted($"/api/v1/campaigns/{id}/delivery-status", new { campaignId = id, queued = created, skippedAsDuplicate = allowed.Count - created, provider = "sandbox", note = "پذیرش شبیه‌سازی‌شده است؛ هیچ پیام واقعی ارسال نمی‌شود." });
}).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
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
        if (segment is null) return (null, "گروه هدف انتخاب‌شده وجود ندارد یا بایگانی شده است؛ فهرست را تازه کنید.");
        return (input with { Audience = segment.Name, AudienceSegmentId = segment.Id }, null);
    }
}

