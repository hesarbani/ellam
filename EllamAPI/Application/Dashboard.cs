namespace Application;
public sealed record DashboardSummary(int Products, int Organizations, int Contacts, int DraftCampaigns);
public sealed record SalesSummary(int Opportunities, int Identified, int Open, int Completed, int Qualified, int Proposal, int Negotiation, int Won, int Lost, int InProgress, int Cancelled, decimal ExpectedValueTotal, decimal WonExpectedValue, int Decided, decimal? WinRatePercent, DateOnly? From, DateOnly? To);
public sealed record ChannelReportRow(Guid Id, string Name, string Type, string Direction, string ConnectionStatus, int InboundMessages, int UnreadMessages, int OutboundMessages, int DraftMessages, int ManualReceipts);
public sealed record ChannelsSummary(int TotalChannels, int ActiveChannels, int ConfiguredChannels, int DisconnectedChannels, int TotalMessages, int InboundMessages, int UnreadMessages, int OutboundMessages, int DraftMessages, int ManuallyRecordedReceipts, int SandboxAcceptedRecipients, int BlockedRecipients, int NeedsReviewRecipients, IReadOnlyList<ChannelReportRow> Channels);
public sealed record CampaignBudgetRow(string Status, int Campaigns, int BudgetedCampaigns, int UnbudgetedCampaigns, decimal PlannedBudget);
public sealed record CostsSummary(int Campaigns, int CampaignsWithBudget, int CampaignsWithoutBudget, decimal PlannedBudgetTotal, string CurrencyCode, decimal? MaxCampaignBudget, bool ActualCostsTracked, IReadOnlyList<CampaignBudgetRow> ByStatus);
public interface IDashboardQuery
{
    Task<DashboardSummary> Get(CancellationToken ct);
    Task<SalesSummary> GetSales(DateOnly? from, DateOnly? to, CancellationToken ct);
    Task<ChannelsSummary> GetChannels(CancellationToken ct);
    Task<CostsSummary> GetCosts(DateOnly? from, DateOnly? to, CancellationToken ct);
}
