using Application;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class ContactInUseException : Exception { }
public sealed class ContactRepository(EllamDbContext db, string? actorId = null) : IContactRepository
{
    public async Task<IReadOnlyList<Contact>> List(CancellationToken ct) => await db.Contacts.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Contact?> Find(Guid id, CancellationToken ct) => db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<bool> OrganizationExists(Guid id, CancellationToken ct) => db.Organizations.AnyAsync(x => x.Id == id && x.MergedIntoOrganizationId == null, ct);
    public async Task Add(Contact item, CancellationToken ct) { db.Contacts.Add(item); await Save(ct); }
    public async Task Save(CancellationToken ct)
    {
        var changed = db.ChangeTracker.Entries<Contact>()
            .Where(x => x.Property(c => c.OrganizationId).IsModified).Select(x => x.Entity.Id).ToArray();
        var updates = db.ChangeTracker.Entries<Contact>().SelectMany(entry => entry.Properties
            .Where(p => p.Metadata.Name != nameof(Contact.Id) && p.Metadata.Name != nameof(Contact.CreatedAt)
                && (p.IsModified || entry.State == EntityState.Added))
            .Select(p => new { entry.Entity.Id, p.Metadata.Name, Value = p.CurrentValue?.ToString() })).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Check while holding the contact write lock. Sales assignment locks the same contact.
        await db.SaveChangesAsync(ct);
        foreach (var id in changed)
            if (await db.Database.SqlQuery<Guid>($"SELECT OpportunityId AS [Value] FROM dbo.SalesLinks WHERE ContactId={id}").AnyAsync(ct))
                throw new ContactInUseException();
        foreach (var update in updates)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT ContactChanges(ContactId, FieldName, NewValue, ActorId)
                VALUES ({update.Id}, {update.Name}, {update.Value}, {actorId ?? "system"})
                """, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeleteIfUnrestricted(Guid id, CancellationToken ct)
    {
        try
        {
            return await db.Contacts.Where(x => x.Id == id && !x.DoNotContact &&
                !db.ContactPermissions.Any(p => p.ContactId == x.Id)).ExecuteDeleteAsync(ct) == 1;
        }
        catch (SqlException ex) when (ex.Number == 547) { throw new ContactInUseException(); }
    }
}
