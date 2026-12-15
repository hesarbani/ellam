using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;

public sealed class ContactPermissionRepository(EllamDbContext db) : IContactPermissionRepository
{
    public async Task<PageResult<ContactPermission>> List(Guid contactId, int page, int pageSize, CancellationToken ct)
    {
        var query = db.ContactPermissions.AsNoTracking().Where(x => x.ContactId == contactId);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PageResult<ContactPermission>(items, total, page, pageSize);
    }
    public async Task<PermissionRecordResult> Add(ContactPermission permission, CancellationToken ct)
    {
        // The serializable read holds a lock until commit so suppression cannot
        // change between the check and insertion of the permission event.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        // Serialize permission events for the same contact, including across API instances.
        var contact = await db.Contacts.FromSqlInterpolated($"SELECT * FROM dbo.Contacts WITH (UPDLOCK, HOLDLOCK) WHERE Id = {permission.ContactId}").AsNoTracking().SingleOrDefaultAsync(ct);
        if (contact is null) return PermissionRecordResult.ContactMissing;
        if (contact.DoNotContact && permission.Decision == PermissionDecision.Granted) return PermissionRecordResult.Suppressed;
        var latest = await db.ContactPermissions.Where(x => x.ContactId == permission.ContactId)
            .MaxAsync(x => (DateTimeOffset?)x.RecordedAt, ct);
        var now = DateTimeOffset.UtcNow;
        permission.RecordedAt = latest.HasValue && latest.Value >= now ? latest.Value.AddTicks(1) : now;
        db.ContactPermissions.Add(permission);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PermissionRecordResult.Recorded;
    }
}
