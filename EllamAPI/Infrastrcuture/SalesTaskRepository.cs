using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class SalesTaskRepository(EllamDbContext db) : ISalesTaskRepository
{
    public async Task<IReadOnlyList<SalesTask>> List(CancellationToken ct) => await db.SalesTasks.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<SalesTask?> Find(Guid id, CancellationToken ct) => db.SalesTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<bool> OpportunityExists(Guid id, CancellationToken ct) => db.Opportunities.AnyAsync(x => x.Id == id, ct);
    public async Task Add(SalesTask item, CancellationToken ct) { db.SalesTasks.Add(item); await db.SaveChangesAsync(ct); }
    public async Task<bool> Save(CancellationToken ct) { try { await db.SaveChangesAsync(ct); return true; } catch (DbUpdateConcurrencyException) { return false; } catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number == 547) { return false; } }
    public async Task<bool> Delete(SalesTask item, CancellationToken ct) { db.SalesTasks.Remove(item); return await Save(ct); }
}
