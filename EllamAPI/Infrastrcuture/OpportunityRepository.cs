using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class OpportunityRepository(EllamDbContext db) : IOpportunityRepository
{
    public async Task<IReadOnlyList<Opportunity>> List(CancellationToken ct) => await db.Opportunities.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Opportunity?> Find(Guid id, CancellationToken ct) => db.Opportunities.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<bool> ReferencesExist(Guid organizationId, Guid productId, CancellationToken ct) => await db.Organizations.AnyAsync(x => x.Id == organizationId && x.MergedIntoOrganizationId == null, ct) && await db.Products.AnyAsync(x => x.Id == productId, ct);
    public async Task<bool> Add(Opportunity item, CancellationToken ct) { db.Opportunities.Add(item); return await Save(ct); }
    public async Task<bool> Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number == 547) { return false; }
    }
    public async Task<bool> Delete(Opportunity item, CancellationToken ct) { db.Opportunities.Remove(item); return await Save(ct); }
}
