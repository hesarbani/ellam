using Domain;
namespace Application;
public sealed record ContactInput(Guid? OrganizationId, string? Name, string? BusinessPhone, string? Position, bool DoNotContact);
public interface IContactRepository
{
    Task<IReadOnlyList<Contact>> List(CancellationToken ct);
    Task<Contact?> Find(Guid id, CancellationToken ct);
    Task<bool> OrganizationExists(Guid id, CancellationToken ct);
    Task Add(Contact item, CancellationToken ct);
    Task Save(CancellationToken ct);
    Task<bool> DeleteIfUnrestricted(Guid id, CancellationToken ct);
}
public sealed class ContactQueries(IContactRepository repository)
{
    public Task<IReadOnlyList<Contact>> List(CancellationToken ct) => repository.List(ct);
    public Task<Contact?> Find(Guid id, CancellationToken ct) => repository.Find(id, ct);
}
public sealed class ContactCommands(IContactRepository repository)
{
    public static string? Validate(ContactInput input) => input.OrganizationId == Guid.Empty ? "شناسه کسب‌وکار معتبر نیست." : string.IsNullOrWhiteSpace(input.Name) && string.IsNullOrWhiteSpace(input.BusinessPhone) ? "نام یا شماره مخاطب الزامی است." : (input.Name?.Trim().Length ?? 0) > 150 || (input.BusinessPhone?.Length ?? 0) > 50 || (input.Position?.Length ?? 0) > 150 ? "طول اطلاعات مخاطب بیش از حد مجاز است." : null;
    public async Task<Contact?> Create(ContactInput input, CancellationToken ct) { if (input.OrganizationId is Guid org && !await repository.OrganizationExists(org, ct)) return null; var item = new Contact(); Apply(item, input); await repository.Add(item, ct); return item; }
    public async Task<Contact?> Update(Guid id, ContactInput input, CancellationToken ct) { var item = await repository.Find(id, ct); if (item is null || (input.OrganizationId is Guid org && !await repository.OrganizationExists(org, ct))) return null; Apply(item, input); await repository.Save(ct); return item; }
    public Task<bool> Delete(Guid id, CancellationToken ct) => repository.DeleteIfUnrestricted(id, ct);
    private static void Apply(Contact item, ContactInput input) { item.OrganizationId = input.OrganizationId; item.Name = input.Name?.Trim() ?? ""; item.BusinessPhone = input.BusinessPhone?.Trim() ?? ""; item.Position = input.Position?.Trim() ?? ""; item.DoNotContact = item.DoNotContact || input.DoNotContact; }
}
