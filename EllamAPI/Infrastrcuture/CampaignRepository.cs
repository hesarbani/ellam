using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class CampaignRepository(EllamDbContext db) : ICampaignRepository
{
    public async Task<IReadOnlyList<Campaign>> List(CancellationToken ct) => await db.Campaigns.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Campaign?> Find(Guid id, CancellationToken ct) => db.Campaigns.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task Add(Campaign item, CancellationToken ct) { db.Campaigns.Add(item); await db.SaveChangesAsync(ct); }
    public async Task Save(CancellationToken ct) => await db.SaveChangesAsync(ct);
    public async Task Delete(Campaign item, CancellationToken ct) { db.Campaigns.Remove(item); await db.SaveChangesAsync(ct); }
    public void AddEvent(CampaignEvent campaignEvent) => db.CampaignEvents.Add(campaignEvent);
    public Task<bool> HasEvents(Guid campaignId, CancellationToken ct) => db.CampaignEvents.AnyAsync(x => x.CampaignId == campaignId, ct);
    public Task<CampaignEvent?> FindSubmission(Guid campaignId, int revision, CancellationToken ct) => db.CampaignEvents.AsNoTracking().SingleOrDefaultAsync(x => x.CampaignId == campaignId && x.Revision == revision && x.Action == "SubmittedForReview", ct);
}
