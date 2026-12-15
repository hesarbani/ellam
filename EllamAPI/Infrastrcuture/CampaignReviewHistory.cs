using System.Text.Json;
using Application;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public sealed class CampaignReviewHistory(EllamDbContext db) : ICampaignReviewHistory
{
    public async Task<PageResult<CampaignReviewHistoryItem>> List(Guid campaignId, int page, int pageSize, CancellationToken ct)
    {
        var query = db.CampaignEvents.AsNoTracking().Where(x => x.CampaignId == campaignId && x.Action == "SubmittedForReview");
        var total = await query.CountAsync(ct);
        var events = await query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var revisions = events.Select(x => x.Revision + 1).ToArray();
        var acknowledgements = await db.CampaignEvents.AsNoTracking().Where(x => x.CampaignId == campaignId && x.Action == "ContentReviewAcknowledged" && revisions.Contains(x.Revision)).Select(x => x.Revision).ToListAsync(ct);
        var items = events.Select(x => new CampaignReviewHistoryItem(x.Id, x.Revision, x.ActorId, x.OccurredAt,
            x.SnapshotJson is null ? null : JsonSerializer.Deserialize<CampaignDraftSnapshot>(x.SnapshotJson), acknowledgements.Contains(x.Revision + 1))).ToArray();
        return new PageResult<CampaignReviewHistoryItem>(items, total, page, pageSize);
    }
}
