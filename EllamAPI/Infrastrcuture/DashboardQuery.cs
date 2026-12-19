using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;
public sealed class DashboardQuery(EllamDbContext db) : IDashboardQuery
{
    public async Task<DashboardSummary> Get(CancellationToken ct) => new(await db.Products.CountAsync(ct), await db.Organizations.CountAsync(x => x.MergedIntoOrganizationId == null, ct), await db.Contacts.CountAsync(ct), await db.Campaigns.CountAsync(x => x.Status == CampaignStatus.Draft, ct));
    public Task<SalesSummary> GetSales(DateOnly? from, DateOnly? to, CancellationToken ct) =>
        new SalesReportQuery(db, new SalesReportFilter { From = from, To = to }).Summary(ct);

    public async Task<ChannelsSummary> GetChannels(CancellationToken ct)
    {
        var channels = await db.CommunicationChannels.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var messageCounts = await db.CommunicationMessages.AsNoTracking().GroupBy(x => x.ChannelId).Select(g => new { Id = g.Key, Inbound = g.Count(x => x.Direction == "Inbound"), Unread = g.Count(x => x.Status == "Unread"), Outbound = g.Count(x => x.Direction == "Outbound"), Drafts = g.Count(x => x.Status == "Draft") }).ToListAsync(ct);
        var receiptsByChannel = await (from receipt in db.CommunicationReceipts.AsNoTracking().Where(x => x.Kind == "Manual") join message in db.CommunicationMessages.AsNoTracking() on receipt.MessageId equals message.Id where message.ChannelId != null group receipt by message.ChannelId!.Value into g select new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var rows = channels.Select(c => { var m = messageCounts.FirstOrDefault(x => x.Id == c.Id); receiptsByChannel.TryGetValue(c.Id, out var r); return new ChannelReportRow(c.Id, c.Name, c.Type, c.Direction, c.Status, m?.Inbound ?? 0, m?.Unread ?? 0, m?.Outbound ?? 0, m?.Drafts ?? 0, r); }).ToArray();
        var campaignStatuses = await db.CampaignRecipients.AsNoTracking().GroupBy(x => x.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Recipients(string status) => campaignStatuses.FirstOrDefault(x => x.Status == status)?.Count ?? 0;
        var manualReceipts = await db.CommunicationReceipts.AsNoTracking().CountAsync(x => x.Kind == "Manual", ct);
        return new ChannelsSummary(channels.Count, channels.Count(x => x.Status == "Active"), channels.Count(x => x.Status == "Configured"), channels.Count(x => x.Status == "Disconnected"), messageCounts.Sum(x => x.Inbound + x.Outbound), messageCounts.Sum(x => x.Inbound), messageCounts.Sum(x => x.Unread), messageCounts.Sum(x => x.Outbound), messageCounts.Sum(x => x.Drafts), manualReceipts, Recipients("SandboxAccepted"), Recipients("Blocked"), Recipients("NeedsReview"), rows);
    }

    public async Task<CostsSummary> GetCosts(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var campaigns = db.Campaigns.AsNoTracking();
        if (from is { } start) campaigns = campaigns.Where(x => x.CreatedAt >= new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
        if (to is { } end) campaigns = campaigns.Where(x => x.CreatedAt < new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
        var totals = await campaigns.GroupBy(x => x.Status).Select(g => new {
            Status = g.Key, Count = g.Count(), Budgeted = g.Count(x => x.Budget != null),
            Total = g.Sum(x => x.Budget ?? 0m)
        }).ToListAsync(ct);
        var rows = totals.Select(x => new CampaignBudgetRow(x.Status.ToString(), x.Count,
            x.Budgeted, x.Count - x.Budgeted, x.Total)).OrderBy(x => x.Status).ToList();
        var settings = await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new WorkspaceConfiguration();
        return new CostsSummary(rows.Sum(x => x.Campaigns), rows.Sum(x => x.BudgetedCampaigns), rows.Sum(x => x.UnbudgetedCampaigns), rows.Sum(x => x.PlannedBudget), settings.CurrencyCode, settings.MaxCampaignBudget, false, rows);
    }
}
