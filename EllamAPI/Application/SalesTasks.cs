using Domain;
namespace Application;
public sealed record SalesTaskInput(string Title, string? Assignee, DateOnly? DueOn, int? Revision = null, Guid? OpportunityId = null);
public interface ISalesTaskRepository
{
    Task<IReadOnlyList<SalesTask>> List(CancellationToken ct);
    Task<SalesTask?> Find(Guid id, CancellationToken ct);
    Task<bool> OpportunityExists(Guid id, CancellationToken ct);
    Task Add(SalesTask item, CancellationToken ct);
    Task<bool> Save(CancellationToken ct);
    Task<bool> Delete(SalesTask item, CancellationToken ct);
}
public sealed class SalesTaskQueries(ISalesTaskRepository repository) { public Task<IReadOnlyList<SalesTask>> List(CancellationToken ct) => repository.List(ct); }
public sealed class SalesTaskCommands(ISalesTaskRepository repository)
{
    public static string? Validate(SalesTaskInput input) => string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 150 ? "عنوان وظیفه الزامی و حداکثر ۱۵۰ نویسه است." : (input.Assignee?.Length ?? 0) > 150 ? "نام مسئول بیش از حد مجاز است." : null;
    public async Task<SalesTask?> Create(SalesTaskInput input, CancellationToken ct) { if(input.OpportunityId is { } id && !await repository.OpportunityExists(id, ct)) return null; var item = new SalesTask(); Apply(item, input); await repository.Add(item, ct); return item; }
    public async Task<SalesTask?> Update(Guid id, SalesTaskInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Status is SalesTaskStatus.Completed or SalesTaskStatus.Cancelled || item.Revision != input.Revision || input.OpportunityId is { } opportunityId && !await repository.OpportunityExists(opportunityId, ct)) return null; Apply(item, input); item.Revision++; return await repository.Save(ct) ? item : null; }
    public async Task<SalesTask?> Complete(Guid id, int revision, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Status is not (SalesTaskStatus.Open or SalesTaskStatus.InProgress) || item.Revision != revision) return null; item.Status = SalesTaskStatus.Completed; item.Revision++; return await repository.Save(ct) ? item : null; }
    public async Task<bool> Delete(Guid id, int revision, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Status is not (SalesTaskStatus.Open or SalesTaskStatus.InProgress) || item.Revision != revision) return false; return await repository.Delete(item, ct); }
    public async Task<SalesTask?> Start(Guid id, int revision, CancellationToken ct) { var item = await repository.Find(id, ct); if(item is null || item.Status != SalesTaskStatus.Open || item.Revision != revision) return null; item.Status = SalesTaskStatus.InProgress; item.Revision++; return await repository.Save(ct) ? item : null; }
    public async Task<SalesTask?> Cancel(Guid id, int revision, CancellationToken ct) { var item = await repository.Find(id, ct); if(item is null || item.Status is SalesTaskStatus.Completed or SalesTaskStatus.Cancelled || item.Revision != revision) return null; item.Status = SalesTaskStatus.Cancelled; item.Revision++; return await repository.Save(ct) ? item : null; }
    private static void Apply(SalesTask item, SalesTaskInput input) { item.Title = input.Title.Trim(); item.Assignee = input.Assignee?.Trim() ?? ""; item.DueOn = input.DueOn; item.OpportunityId = input.OpportunityId; }
}
