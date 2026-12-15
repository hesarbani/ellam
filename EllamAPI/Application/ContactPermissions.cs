using Domain;
namespace Application;

public sealed record ContactPermissionInput(PermissionChannel? Channel, string? Purpose, PermissionDecision? Decision, string? Evidence);
public enum PermissionRecordResult { Recorded, ContactMissing, Suppressed }
public interface IContactPermissionRepository
{
    Task<PageResult<ContactPermission>> List(Guid contactId, int page, int pageSize, CancellationToken ct);
    Task<PermissionRecordResult> Add(ContactPermission permission, CancellationToken ct);
}
public sealed class ContactPermissionService(IContactPermissionRepository repository)
{
    public Task<PageResult<ContactPermission>> List(Guid contactId, int page, int pageSize, CancellationToken ct) => repository.List(contactId, page, pageSize, ct);
    public async Task<(ContactPermission? Item, string? Error)> Record(Guid contactId, ContactPermissionInput input, string actorId, CancellationToken ct)
    {
        if (!input.Channel.HasValue || !Enum.IsDefined(input.Channel.Value) || !input.Decision.HasValue || !Enum.IsDefined(input.Decision.Value) || string.IsNullOrWhiteSpace(input.Purpose) || input.Purpose.Trim().Length > 100 || string.IsNullOrWhiteSpace(input.Evidence) || input.Evidence.Trim().Length > 1000)
            return (null, "کانال، هدف و مستندات معتبر الزامی است.");
        var permission = new ContactPermission { ContactId = contactId, Channel = input.Channel.Value, Purpose = input.Purpose.Trim(), Decision = input.Decision.Value, Evidence = input.Evidence.Trim(), ActorId = actorId };
        var result = await repository.Add(permission, ct);
        return result switch { PermissionRecordResult.Recorded => (permission, null), PermissionRecordResult.ContactMissing => (null, "مخاطب پیدا نشد."), _ => (null, "برای مخاطب دارای منع تماس نمی‌توان اجازه ثبت کرد.") };
    }
}
