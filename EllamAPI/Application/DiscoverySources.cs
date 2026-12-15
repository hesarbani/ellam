using Domain;
namespace Application;

public sealed record DiscoverySourceInput(string Name, string BaseUrl, string? Notes, int? Revision = null);
public interface IDiscoverySourceRepository
{
    Task<IReadOnlyList<DiscoverySource>> List(CancellationToken ct);
    Task<DiscoverySource?> Find(Guid id, CancellationToken ct);
    Task<DiscoverySource?> FindReadOnly(Guid id, CancellationToken ct);
    Task Add(DiscoverySource source, CancellationToken ct);
    Task Save(CancellationToken ct);
    Task Delete(DiscoverySource source, CancellationToken ct);
    void AddEvent(SourceReviewEvent sourceEvent);
    Task<bool> HasEvents(Guid id, CancellationToken ct);
    Task<bool> HostExists(string hostKey, Guid? exceptId, CancellationToken ct);
}
public sealed class DuplicateDiscoverySourceException : Exception;
public sealed class DiscoverySourceQueries(IDiscoverySourceRepository repository)
{
    public Task<IReadOnlyList<DiscoverySource>> List(CancellationToken ct) => repository.List(ct);
    public Task<DiscoverySource?> Find(Guid id, CancellationToken ct) => repository.FindReadOnly(id, ct);
}
public sealed class DiscoverySourceCommands(IDiscoverySourceRepository repository)
{
    public static string? Validate(DiscoverySourceInput input) => string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150 ? "نام منبع الزامی و حداکثر ۱۵۰ نویسه است." : string.IsNullOrWhiteSpace(input.BaseUrl) || input.BaseUrl.Length > 1000 || !Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ? "نشانی HTTPS معتبر و بدون اطلاعات ورود لازم است." : (input.Notes?.Length ?? 0) > 1000 ? "توضیحات بیش از حد مجاز است." : null;
    public static string HostKey(string url) { var uri = new Uri(url.Trim()); return uri.IdnHost.ToLowerInvariant() + (uri.IsDefaultPort ? "" : $":{uri.Port}"); }
    public async Task<DiscoverySource> Create(DiscoverySourceInput input, CancellationToken ct) { var item = new DiscoverySource(); Apply(item, input); if (await repository.HostExists(item.SourceHostKey!, null, ct)) throw new DuplicateDiscoverySourceException(); await repository.Add(item, ct); return item; }
    public async Task<DiscoverySource?> Update(Guid id, DiscoverySourceInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Revision != input.Revision) return null; var key = HostKey(input.BaseUrl); if (await repository.HostExists(key, id, ct) || (item.SourceHostKey != null && item.SourceHostKey != key && await repository.HostExists(item.SourceHostKey, id, ct))) throw new DuplicateDiscoverySourceException(); Apply(item, input); item.Status = SourceReviewStatus.Pending; item.Revision++; await repository.Save(ct); return item; }
    public async Task<bool> Delete(Guid id, int expectedRevision, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Revision != expectedRevision || item.Status != SourceReviewStatus.Pending || await repository.HasEvents(id, ct) || (item.SourceHostKey != null && await repository.HostExists(item.SourceHostKey, id, ct))) return false; await repository.Delete(item, ct); return true; }
    public async Task<(DiscoverySource? Item, string? Error)> Approve(Guid id, int revision, string evidence, bool termsReviewed, string actorId, CancellationToken ct)
    {
        if (!termsReviewed || string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 1000) return (null, "ثبت دلیل و تأیید بررسی شرایط دسترسی الزامی است.");
        var item = await repository.Find(id, ct);
        if (item is null || item.Status != SourceReviewStatus.Pending || item.Revision != revision) return (null, "منبع یا نسخه آن تغییر کرده است؛ دوباره بررسی کنید.");
        item.Status = SourceReviewStatus.Approved; item.Revision++;
        repository.AddEvent(new SourceReviewEvent { SourceId = id, Revision = item.Revision, ActorId = actorId, Evidence = evidence.Trim(), Action = "AccessReviewed" });
        await repository.Save(ct); return (item, null);
    }
    public async Task<(DiscoverySource? Item, string? Error)> Suspend(Guid id, int revision, string actorId, CancellationToken ct)
    {
        var item = await repository.Find(id, ct);
        if (item is null || item.Status != SourceReviewStatus.Approved || item.Revision != revision) return (null, "منبع یا نسخه آن تغییر کرده است؛ دوباره بررسی کنید.");
        item.Status = SourceReviewStatus.Suspended; item.Revision++;
        repository.AddEvent(new SourceReviewEvent { SourceId = id, Revision = item.Revision, ActorId = actorId, Evidence = "", Action = "Suspended" });
        await repository.Save(ct); return (item, null);
    }
    private static void Apply(DiscoverySource item, DiscoverySourceInput input) { item.Name = input.Name.Trim(); item.BaseUrl = input.BaseUrl.Trim(); item.SourceHostKey = HostKey(input.BaseUrl); item.Notes = input.Notes?.Trim() ?? ""; }
}
