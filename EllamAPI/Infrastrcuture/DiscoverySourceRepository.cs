using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
namespace Infrastrcuture;
public sealed class DiscoverySourceRepository(EllamDbContext db) : IDiscoverySourceRepository
{
    public async Task<IReadOnlyList<DiscoverySource>> List(CancellationToken ct) => await db.DiscoverySources.AsNoTracking().OrderByDescending(s => s.CreatedAt).Take(100).ToListAsync(ct);
    public Task<DiscoverySource?> Find(Guid id, CancellationToken ct) => db.DiscoverySources.FirstOrDefaultAsync(x => x.Id == id, ct);
    public Task<DiscoverySource?> FindReadOnly(Guid id, CancellationToken ct) => db.DiscoverySources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task Add(DiscoverySource item, CancellationToken ct) { db.DiscoverySources.Add(item); await Save(ct); }
    public async Task Save(CancellationToken ct) { try { await db.SaveChangesAsync(ct); } catch (DbUpdateException e) when (e.InnerException is SqlException sql && (sql.Number == 2601 || sql.Number == 2627) && sql.Message.Contains("IX_DiscoverySources_SourceHostKey", StringComparison.Ordinal)) { throw new DuplicateDiscoverySourceException(); } }
    public async Task<bool> HostExists(string hostKey, Guid? exceptId, CancellationToken ct)
    {
        if (await db.DiscoverySources.AsNoTracking().AnyAsync(x => x.Id != exceptId && x.SourceHostKey == hostKey, ct)) return true;
        var legacyUrls = await db.DiscoverySources.AsNoTracking().Where(x => x.Id != exceptId && x.SourceHostKey == null).Select(x => x.BaseUrl).ToListAsync(ct);
        return legacyUrls.Any(url => DiscoverySourceCommands.HostKey(url) == hostKey);
    }
    public async Task Delete(DiscoverySource item, CancellationToken ct) { db.DiscoverySources.Remove(item); await db.SaveChangesAsync(ct); }
    public void AddEvent(SourceReviewEvent sourceEvent) => db.SourceReviewEvents.Add(sourceEvent);
    public Task<bool> HasEvents(Guid id, CancellationToken ct) => db.SourceReviewEvents.AnyAsync(x => x.SourceId == id, ct);
}
