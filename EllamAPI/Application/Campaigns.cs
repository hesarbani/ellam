using Domain;
using System.Text.Json;
namespace Application;

public sealed record CampaignInput(string Name, string? Product, string? Audience, string? Goal, string? Channel, decimal? Budget, DateOnly? StartsOn, DateOnly? EndsOn, int? Revision = null, Guid? ProductId = null, DateTimeOffset? ProductUpdatedAt = null, string? Purpose = null, PermissionChannel? DeliveryChannel = null, string? MessageContent = null, Guid? AudienceSegmentId = null, bool AllowSmsPreparation = false);
public sealed record CampaignPreview(Guid CampaignId, int Revision, string Status, IReadOnlyList<string> MissingFields, IReadOnlyList<string> ActivationBlockers, bool CanSubmitForReview);
public sealed record CampaignDraftSnapshot(Guid CampaignId, int DraftRevision, string Name, string Product, string Audience, string Goal, string Channel, decimal? Budget, DateOnly? StartsOn, DateOnly? EndsOn, Guid? ProductId = null, string Purpose = "", PermissionChannel? DeliveryChannel = null, string MessageContent = "", DateTimeOffset? ProductUpdatedAt = null, Guid? AudienceSegmentId = null, bool AllowSmsPreparation = false);
public sealed record CampaignReviewHistoryItem(Guid EventId, int ReviewRevision, string ActorId, DateTimeOffset OccurredAt, CampaignDraftSnapshot? Snapshot, bool ContentReviewAcknowledged);
public interface ICampaignReviewHistory
{
    Task<PageResult<CampaignReviewHistoryItem>> List(Guid campaignId, int page, int pageSize, CancellationToken ct);
}
public interface ICampaignRepository
{
    Task<IReadOnlyList<Campaign>> List(CancellationToken cancellationToken);
    Task<Campaign?> Find(Guid id, CancellationToken cancellationToken);
    Task Add(Campaign campaign, CancellationToken cancellationToken);
    Task Save(CancellationToken cancellationToken);
    Task Delete(Campaign campaign, CancellationToken cancellationToken);
    void AddEvent(CampaignEvent campaignEvent);
    Task<bool> HasEvents(Guid campaignId, CancellationToken cancellationToken);
    Task<CampaignEvent?> FindSubmission(Guid campaignId, int revision, CancellationToken cancellationToken);
}
public sealed class CampaignCommands(ICampaignRepository repository)
{
    public static string? Validate(CampaignInput input) => string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150 ? "Campaign name must contain 1 to 150 characters." : (input.Product?.Length ?? 0) > 200 || (input.Audience?.Length ?? 0) > 200 || (input.Goal?.Length ?? 0) > 500 || (input.Channel?.Length ?? 0) > 200 || (input.Purpose?.Length ?? 0) > 100 || (input.MessageContent?.Length ?? 0) > 10000 || (input.DeliveryChannel.HasValue && !Enum.IsDefined(input.DeliveryChannel.Value)) ? "Campaign information exceeds the allowed length or contains an invalid channel." : input.Budget is < 0 or > 9999999999999999.99m || (input.Budget.HasValue && decimal.Round(input.Budget.Value, 2) != input.Budget.Value) ? "Budget must be non-negative, with at most 16 integer and two decimal digits." : input.StartsOn > input.EndsOn ? "End date cannot precede start date." : null;
    public async Task<Campaign> Create(CampaignInput input, CancellationToken ct) { var campaign = new Campaign(); Apply(campaign, input); await repository.Add(campaign, ct); return campaign; }
    public async Task<Campaign?> Update(Guid id, CampaignInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Status != CampaignStatus.Draft || item.Revision != input.Revision) return null; Apply(item, input); item.Revision++; await repository.Save(ct); return item; }
    public async Task<bool> Delete(Guid id, int expectedRevision, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Status != CampaignStatus.Draft || item.Revision != expectedRevision || await repository.HasEvents(id, ct)) return false; await repository.Delete(item, ct); return true; }
    private static void Apply(Campaign c, CampaignInput i) { c.ProviderMode = i.AllowSmsPreparation ? "manual-sms" : "sandbox"; c.Name = i.Name.Trim(); c.Product = i.Product?.Trim() ?? ""; c.Audience = i.Audience?.Trim() ?? ""; c.AudienceSegmentId = i.AudienceSegmentId; c.Goal = i.Goal?.Trim() ?? ""; c.Channel = i.Channel?.Trim() ?? ""; c.DeliveryChannel = i.DeliveryChannel; c.Purpose = i.Purpose?.Trim() ?? ""; c.ProductId = i.ProductId; c.ProductUpdatedAt = i.ProductUpdatedAt; c.MessageContent = i.MessageContent?.Trim() ?? ""; c.Budget = i.Budget; c.StartsOn = i.StartsOn; c.EndsOn = i.EndsOn; }
    public async Task<(Campaign? Item, string? Error)> SubmitForReview(Guid id, int expectedRevision, string actorId, CancellationToken ct)
    {
        var item = await repository.Find(id, ct);
        if (item is null) return (null, "کمپین پیدا نشد.");
        if (item.Status != CampaignStatus.Draft || item.Revision != expectedRevision) return (null, "وضعیت یا نسخه کمپین تغییر کرده است؛ دوباره بررسی کنید.");
        var preview = BuildPreview(item);
        if (!preview.CanSubmitForReview) return (null, "اطلاعات لازم برای بررسی کامل نیست.");
        var snapshot = new CampaignDraftSnapshot(item.Id, item.Revision, item.Name, item.Product, item.Audience, item.Goal, item.Channel, item.Budget, item.StartsOn, item.EndsOn, item.ProductId, item.Purpose, item.DeliveryChannel, item.MessageContent, item.ProductUpdatedAt, item.AudienceSegmentId, item.ProviderMode == "manual-sms");
        item.Status = CampaignStatus.Review; item.Revision++;
        repository.AddEvent(new CampaignEvent { CampaignId = item.Id, Revision = item.Revision, Action = "SubmittedForReview", ActorId = actorId, SnapshotJson = JsonSerializer.Serialize(snapshot) });
        await repository.Save(ct); return (item, null);
    }
    public async Task<(Campaign? Item, string? Error)> ReturnToDraft(Guid id, int expectedRevision, string actorId, CancellationToken ct)
    {
        var item = await repository.Find(id, ct);
        if (item is null) return (null, "کمپین پیدا نشد.");
        if (item.Status != CampaignStatus.Review || item.Revision != expectedRevision) return (null, "وضعیت یا نسخه کمپین تغییر کرده است؛ دوباره بررسی کنید.");
        item.Status = CampaignStatus.Draft; item.Revision++;
        repository.AddEvent(new CampaignEvent { CampaignId = item.Id, Revision = item.Revision, Action = "ReturnedToDraft", ActorId = actorId });
        await repository.Save(ct); return (item, null);
    }
    // This records a content review only. It does not authorize delivery or change the campaign status.
    public async Task<(Campaign? Item, string? Error)> AcknowledgeContentReview(Guid id, int expectedRevision, string actorId, CancellationToken ct)
    {
        var item = await repository.Find(id, ct);
        if (item is null || item.Status != CampaignStatus.Review || item.Revision != expectedRevision)
            return (null, "وضعیت یا نسخه کمپین تغییر کرده است؛ دوباره بررسی کنید.");
        var submission = await repository.FindSubmission(id, expectedRevision, ct);
        CampaignDraftSnapshot? snapshot;
        try { snapshot = submission?.SnapshotJson is { } json ? JsonSerializer.Deserialize<CampaignDraftSnapshot>(json) : null; }
        catch (JsonException) { snapshot = null; }
        var current = new CampaignDraftSnapshot(item.Id, expectedRevision - 1, item.Name, item.Product, item.Audience, item.Goal, item.Channel, item.Budget, item.StartsOn, item.EndsOn, item.ProductId, item.Purpose, item.DeliveryChannel, item.MessageContent, item.ProductUpdatedAt, item.AudienceSegmentId, item.ProviderMode == "manual-sms");
        if (snapshot is null || snapshot != current)
            return (null, "نسخه محتوای ارسالی برای بررسی موجود یا معتبر نیست؛ کمپین را دوباره به پیش‌نویس برگردانید.");
        item.Revision++;
        repository.AddEvent(new CampaignEvent { CampaignId = item.Id, Revision = item.Revision, Action = "ContentReviewAcknowledged", ActorId = actorId, SnapshotJson = submission!.SnapshotJson });
        await repository.Save(ct);
        return (item, null);
    }
    public static CampaignPreview BuildPreview(Campaign item)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(item.Product)) missing.Add("محصول");
        if (string.IsNullOrWhiteSpace(item.Audience)) missing.Add("مخاطب هدف");
        if (!item.AudienceSegmentId.HasValue) missing.Add("گروه هدف معتبر و متصل");
        if (string.IsNullOrWhiteSpace(item.Goal)) missing.Add("هدف");
        if (string.IsNullOrWhiteSpace(item.MessageContent)) missing.Add("متن پیام تأییدشده");
        if (string.IsNullOrWhiteSpace(item.Channel)) missing.Add("کانال");
        if (item.DeliveryChannel is null || !Enum.IsDefined(item.DeliveryChannel.Value)) missing.Add("نوع کانال ارسال");
        if (string.IsNullOrWhiteSpace(item.Purpose) || item.Purpose.Length > 100) missing.Add("هدف مجوز تماس");
        if (!item.ProductId.HasValue) missing.Add("محصول منتشرشده و نسخه آن");
        if (item.ProductId.HasValue && item.ProductUpdatedAt is null) missing.Add("نسخهٔ محصول");
        if (item.Budget is null or <= 0) missing.Add("بودجه مثبت");
        if (item.StartsOn is null) missing.Add("تاریخ شروع");
        if (item.EndsOn is null) missing.Add("تاریخ پایان");
        return new CampaignPreview(item.Id, item.Revision, item.Status.ToString(), missing,
            ["مجوز مخاطبان و منع تماس هنگام صف‌گذاری و ارسال دوباره بررسی می‌شود.", "اجرای آزمایشی پیام واقعی نمی‌فرستد. پیامک واقعی فقط در حالت مجاز و با تأیید جداگانهٔ هر گیرنده ممکن است.", "پذیرش ارائه‌دهنده به‌تنهایی تحویل پیام را اثبات نمی‌کند."],
            item.Status == CampaignStatus.Draft && missing.Count == 0);
    }
}
public sealed class CampaignQueries(ICampaignRepository repository) { public Task<IReadOnlyList<Campaign>> List(CancellationToken ct) => repository.List(ct); public Task<Campaign?> Find(Guid id, CancellationToken ct) => repository.Find(id, ct); }
