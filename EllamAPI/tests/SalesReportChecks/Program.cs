using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data;
using System.Data.Common;

// Exercise SQL generation without connecting to a server. Fake empty rows for list queries.
var probe = new CommandProbe();
var options = new DbContextOptionsBuilder<EllamDbContext>()
    .UseSqlServer("Server=localhost;Database=EllamOffline;Integrated Security=True")
    .AddInterceptors(new OfflineConnection(), probe).Options;
await using var db = new EllamDbContext(options);
var filter = new SalesReportFilter
{
    From = new DateOnly(2026,1,1), To = new DateOnly(2026,2,1),
    Assignee = "agent", Product = "product", Organization = "company", Source = "source"
};
var query = new SalesReportQuery(db, filter);
var summary = await query.Summary(default);
if (summary.WinRatePercent != null || summary.Opportunities != 0) throw new Exception("Empty counts");
foreach (var metric in new[] { "All", "Won", "Lost", "Decided", "InProgress", "Open" })
    if (await query.Records(metric, 2, default) == null) throw new Exception(metric);
if (await query.Records("999", 1, default) != null) throw new Exception("Unknown metric accepted");
await query.Contracts(2, default);
if (probe.Paged != 7) throw new Exception("Missing server-side pagination");
Console.WriteLine("Sales report query translation and empty result checks passed.");

sealed class OfflineConnection : DbConnectionInterceptor
{
    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(InterceptionResult.Suppress());
}

sealed class CommandProbe : DbCommandInterceptor
{
    public int Paged;
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        var sql = command.CommandText;
        foreach (var term in new[] { "DiscoverySources", "Products", "Organizations", "CreatedAt" })
            if (!sql.Contains(term)) throw new Exception("Missing filter " + term);
        if (sql.Contains("OFFSET")) Paged++;
        var data = new DataTable();
        if (sql.StartsWith("SELECT COUNT(*)"))
        {
            data.Columns.Add("Count", typeof(int));
            data.Rows.Add(0);
        }
        return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(data.CreateDataReader()));
    }
}
