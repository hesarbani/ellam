using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class ContactRepository(EllamDbContext db) : IContactRepository
{
    public async Task<IReadOnlyList<Contact>> List(CancellationToken ct) => await db.Contacts.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Contact?> Find(Guid id, CancellationToken ct) => db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<bool> OrganizationExists(Guid id, CancellationToken ct) => db.Organizations.AnyAsync(x => x.Id == id && x.MergedIntoOrganizationId == null, ct);
    public async Task Add(Contact item, CancellationToken ct) { db.Contacts.Add(item); await db.SaveChangesAsync(ct); }
    public async Task Save(CancellationToken ct) => await db.SaveChangesAsync(ct);
    public async Task<bool> DeleteIfUnrestricted(Guid id, CancellationToken ct) =>
        await db.Contacts.Where(x => x.Id == id && !x.DoNotContact && !db.ContactPermissions.Any(p => p.ContactId == x.Id)).ExecuteDeleteAsync(ct) == 1;
}
