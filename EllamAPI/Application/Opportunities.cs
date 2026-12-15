using Domain;
namespace Application;
public sealed record OpportunityInput(string Title, Guid OrganizationId, Guid ProductId, string? Evidence, int? Revision = null, string? AssignedTo = null, decimal? ExpectedValue = null);
public sealed record OpportunityStageInput(int Revision, OpportunityStage Stage, string? LostReason = null);
public interface IOpportunityRepository
{
    Task<IReadOnlyList<Opportunity>> List(CancellationToken ct);
    Task<Opportunity?> Find(Guid id, CancellationToken ct);
    Task<bool> ReferencesExist(Guid organizationId, Guid productId, CancellationToken ct);
    Task<bool> Add(Opportunity item, CancellationToken ct);
    Task<bool> Save(CancellationToken ct);
    Task<bool> Delete(Opportunity item, CancellationToken ct);
}
public sealed class OpportunityQueries(IOpportunityRepository repository) { public Task<IReadOnlyList<Opportunity>> List(CancellationToken ct) => repository.List(ct); }
public sealed class OpportunityCommands(IOpportunityRepository repository)
{
    public static string? Validate(OpportunityInput input) => string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 150 ? "عنوان فرصت الزامی و حداکثر ۱۵۰ نویسه است." : input.ProductId == Guid.Empty || input.OrganizationId == Guid.Empty ? "محصول و کسب‌وکار الزامی هستند." : (input.Evidence?.Length ?? 0) > 1000 ? "طول شواهد بیش از حد مجاز است." : (input.AssignedTo?.Length ?? 0) > 150 ? "نام مسئول بیش از حد مجاز است." : input.ExpectedValue is < 0 or > 9999999999999999.99m ? "ارزش مورد انتظار خارج از محدوده مجاز است." : null;
    public async Task<Opportunity?> Create(OpportunityInput input, CancellationToken ct) { if (!await repository.ReferencesExist(input.OrganizationId, input.ProductId, ct)) return null; var item = new Opportunity(); Apply(item, input); return await repository.Add(item, ct) ? item : null; }
    public async Task<Opportunity?> Update(Guid id, OpportunityInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Stage is OpportunityStage.Won or OpportunityStage.Lost || item.Revision != input.Revision || !await repository.ReferencesExist(input.OrganizationId, input.ProductId, ct)) return null; Apply(item, input); item.Revision++; return await repository.Save(ct) ? item : null; }
    public async Task<Opportunity?> Move(Guid id, OpportunityStageInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Revision != input.Revision || item.Stage is OpportunityStage.Won or OpportunityStage.Lost || !Enum.IsDefined(input.Stage)) return null; var valid = input.Stage == OpportunityStage.Lost || (int)input.Stage == (int)item.Stage + 1; if (!valid || (input.Stage == OpportunityStage.Lost && string.IsNullOrWhiteSpace(input.LostReason)) || (input.LostReason?.Length ?? 0) > 500) return null; item.Stage = input.Stage; item.LostReason = input.Stage == OpportunityStage.Lost ? input.LostReason!.Trim() : ""; item.Revision++; return await repository.Save(ct) ? item : null; }
    public async Task<bool> Delete(Guid id, int revision, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || item.Stage != OpportunityStage.Identified || item.Revision != revision) return false; return await repository.Delete(item, ct); }
    private static void Apply(Opportunity item, OpportunityInput input) { item.Title = input.Title.Trim(); item.OrganizationId = input.OrganizationId; item.ProductId = input.ProductId; item.Evidence = input.Evidence?.Trim() ?? ""; item.AssignedTo = input.AssignedTo?.Trim() ?? ""; item.ExpectedValue = input.ExpectedValue; }
}
