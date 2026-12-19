using Application;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public sealed class SalesReportFilter
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Organization { get; set; }
    public string? Product { get; set; }
    public string? Source { get; set; }
    public string? Assignee { get; set; }

    public bool IsValid() => new[] { Organization, Product, Source, Assignee }.All(x => x is null || x.Length <= 120);
}

public sealed class SalesReportQuery(EllamDbContext db, SalesReportFilter filter)
{
    private (IQueryable<Opportunity>, IQueryable<SalesTask>) Filtered()
    {
        var opportunities = db.Opportunities.AsNoTracking();
        var tasks = db.SalesTasks.AsNoTracking();
        var organization = filter.Organization?.Trim();
        var source = filter.Source?.Trim();
        var product = filter.Product?.Trim();
        var assignee = filter.Assignee?.Trim();
        if (!string.IsNullOrEmpty(organization))
            opportunities = opportunities.Where(o => db.Organizations.Any(x => x.Id == o.OrganizationId && x.Name.Contains(organization)));
        if (!string.IsNullOrEmpty(source))
            opportunities = opportunities.Where(o => db.Organizations.Any(x => x.Id == o.OrganizationId &&
                db.DiscoverySources.Any(s => s.Id == x.SourceId && s.Name.Contains(source))));
        if (!string.IsNullOrEmpty(product))
            opportunities = opportunities.Where(o => db.Products.Any(x => x.Id == o.ProductId && x.Name.Contains(product)));
        if (!string.IsNullOrEmpty(product) || !string.IsNullOrEmpty(organization) || !string.IsNullOrEmpty(source))
        {
            var linked = opportunities.Select(o => o.Id);
            tasks = tasks.Where(t => t.OpportunityId.HasValue && linked.Contains(t.OpportunityId.Value));
        }
        if (!string.IsNullOrEmpty(assignee))
        {
            tasks = tasks.Where(t => t.Assignee.Contains(assignee));
            opportunities = opportunities.Where(o => o.AssignedTo.Contains(assignee));
        }
        if (filter.From is { } start)
        {
            var lower = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            opportunities = opportunities.Where(o => o.CreatedAt >= lower);
            tasks = tasks.Where(t => t.CreatedAt >= lower);
        }
        if (filter.To is { } end && end != DateOnly.MaxValue)
        {
            var upper = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            opportunities = opportunities.Where(o => o.CreatedAt < upper);
            tasks = tasks.Where(t => t.CreatedAt < upper);
        }
        return (opportunities, tasks);
    }

    public async Task<SalesSummary> Summary(CancellationToken ct)
    {
        var (opportunities, tasks) = Filtered();
        var stages = await opportunities.GroupBy(x => x.Stage).Select(g => new { Stage = g.Key, Count = g.Count(), ExpectedValue = g.Sum(x => x.ExpectedValue ?? 0m) }).ToListAsync(ct);
        var taskStatuses = await tasks.GroupBy(x => x.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Stage(OpportunityStage stage) => stages.FirstOrDefault(x => x.Stage == stage)?.Count ?? 0;
        int TaskStatus(SalesTaskStatus status) => taskStatuses.FirstOrDefault(x => x.Status == status)?.Count ?? 0;
        var decided = Stage(OpportunityStage.Won) + Stage(OpportunityStage.Lost);
        return new SalesSummary(stages.Sum(x => x.Count), Stage(OpportunityStage.Identified), TaskStatus(SalesTaskStatus.Open), TaskStatus(SalesTaskStatus.Completed), Stage(OpportunityStage.Qualified), Stage(OpportunityStage.Proposal), Stage(OpportunityStage.Negotiation), Stage(OpportunityStage.Won), Stage(OpportunityStage.Lost), TaskStatus(SalesTaskStatus.InProgress), TaskStatus(SalesTaskStatus.Cancelled), stages.Sum(x => x.ExpectedValue), stages.FirstOrDefault(x => x.Stage == OpportunityStage.Won)?.ExpectedValue ?? 0m, decided, decided == 0 ? null : decimal.Round(100m * Stage(OpportunityStage.Won) / decided, 2), filter.From, filter.To);
    }

    private sealed class Contract
    {
        public Guid OpportunityId { get; set; }
        public string CurrencyCode { get; set; } = "";
        public decimal Total { get; set; }
        public DateTimeOffset? Signed { get; set; }
    }

    public async Task<object> Contracts(int page, CancellationToken ct)
    {
        const int pageSize = 20;
        var (opportunities, _) = Filtered();
        var contracts = db.Database.SqlQuery<Contract>($"""
            SELECT c.OpportunityId, q.CurrencyCode, q.Total, e.OccurredAt AS Signed
            FROM dbo.SalesContracts c
            JOIN dbo.SalesQuotes q ON q.OpportunityId=c.OpportunityId AND q.VersionNo=c.VersionNo
            LEFT JOIN dbo.SalesEvents e ON e.OpportunityId=c.OpportunityId AND e.Revision=c.Revision
            """);
        var query = from o in opportunities
                    join c in contracts on o.Id equals c.OpportunityId
                    select new { o.Id, o.Title, o.CreatedAt, c.CurrencyCode, c.Total, c.Signed };
        var currencies = await query.GroupBy(x => x.CurrencyCode)
            .Select(g => new { Currency = g.Key, Count = g.Count(), Total = g.Sum(x => x.Total) })
            .OrderBy(x => x.Currency).ToListAsync(ct);
        var items = await query.OrderByDescending(x => x.Signed).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new { currencies, total = currencies.Sum(x => x.Count), items, pageSize };
    }

    public async Task<object?> Records(string metric, int page, CancellationToken ct)
    {
        const int pageSize = 20;
        var (opportunities, tasks) = Filtered();
        if (Enum.TryParse<SalesTaskStatus>(metric, out var status) && status.ToString() == metric && Enum.IsDefined(status))
        {
            tasks = tasks.Where(t => t.Status == status);
            var total = await tasks.CountAsync(ct);
            var items = await tasks.OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(t => new { t.Id, t.Title, t.CreatedAt, t.Assignee, t.DueOn, Opportunity = t.Opportunity == null ? null : t.Opportunity.Title })
                .ToListAsync(ct);
            return new { total, items, pageSize };
        }
        if (metric == "Decided")
            opportunities = opportunities.Where(o => o.Stage == OpportunityStage.Won || o.Stage == OpportunityStage.Lost);
        else if (Enum.TryParse<OpportunityStage>(metric, out var stage) && stage.ToString() == metric && Enum.IsDefined(stage))
            opportunities = opportunities.Where(o => o.Stage == stage);
        else if (metric != "All")
            return null;

        var count = await opportunities.CountAsync(ct);
        var rows = await opportunities.OrderByDescending(o => o.CreatedAt).ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new {
                o.Id, o.Title, o.CreatedAt, Assignee = o.AssignedTo, o.ExpectedValue,
                Stage = o.Stage.ToString(), o.LostReason,
                Product = db.Products.Where(p => p.Id == o.ProductId).Select(p => p.Name).FirstOrDefault(),
                Organization = db.Organizations.Where(x => x.Id == o.OrganizationId).Select(x => x.Name).FirstOrDefault()
            }).ToListAsync(ct);
        return new { total = count, items = rows, pageSize };
    }
}
