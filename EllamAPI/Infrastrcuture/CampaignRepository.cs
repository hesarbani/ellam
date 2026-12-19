using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Infrastrcuture;
public sealed class CampaignRepository(EllamDbContext db) : ICampaignRepository
{
    public async Task<IReadOnlyList<Campaign>> List(CancellationToken ct) => await db.Campaigns.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Campaign?> Find(Guid id, CancellationToken ct) => db.Campaigns.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task Add(Campaign item, CancellationToken ct) { db.Campaigns.Add(item); await db.SaveChangesAsync(ct); }
    public async Task Save(CancellationToken ct)
    {
        var review = db.ChangeTracker.Entries<CampaignEvent>().SingleOrDefault(e =>
            e.State == EntityState.Added && e.Entity.Action == "SubmittedForReview")?.Entity;
        if (review?.SnapshotJson == null ||
            JsonSerializer.Deserialize<CampaignDraftSnapshot>(review.SnapshotJson)?.ProductId is not Guid productId)
        {
            await db.SaveChangesAsync(ct);
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        // Keep version references only. Access to the actual text is rechecked at retrieval time.
        var snapshot = JsonNode.Parse(review.SnapshotJson)!.AsObject();
        var campaign = db.ChangeTracker.Entries<Campaign>().Single(e => e.Entity.Id == review.CampaignId).Entity;
        snapshot["SegmentRevision"] = await db.CustomerSegments.Where(x => x.Id == campaign.AudienceSegmentId)
            .Select(x => (int?)x.Revision).SingleOrDefaultAsync(ct);
        var settings = await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new WorkspaceConfiguration();
        snapshot["CurrencyCode"] = settings.CurrencyCode;
        snapshot["TimeZoneId"] = settings.TimeZoneId;
        var answers = await db.Set<ProductKnowledge>().Where(x => x.ProductId == productId && x.Status == "Confirmed")
            .ToDictionaryAsync(x => x.Key,x => x.Revision,ct);
        var documents = await db.Set<KnowledgeDocument>().Where(x => x.ProductId == productId && x.Status == "Approved")
            .ToDictionaryAsync(x => x.Id,x => x.Revision,ct);
        snapshot["Knowledge"] = JsonSerializer.SerializeToNode(new CampaignKnowledge(answers,documents));
        review.SnapshotJson = snapshot.ToJsonString();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
    public async Task Delete(Campaign item, CancellationToken ct) { db.Campaigns.Remove(item); await db.SaveChangesAsync(ct); }
    public void AddEvent(CampaignEvent campaignEvent) => db.CampaignEvents.Add(campaignEvent);
    public Task<bool> HasEvents(Guid campaignId, CancellationToken ct) => db.CampaignEvents.AnyAsync(x => x.CampaignId == campaignId, ct);
    public Task<CampaignEvent?> FindSubmission(Guid campaignId, int revision, CancellationToken ct) => db.CampaignEvents.AsNoTracking().SingleOrDefaultAsync(x => x.CampaignId == campaignId && x.Revision == revision && x.Action == "SubmittedForReview", ct);
}
public sealed record CampaignKnowledge(Dictionary<string,int> Answers, Dictionary<Guid,int> Documents);
