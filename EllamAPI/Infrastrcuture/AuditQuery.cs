using Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
namespace Infrastrcuture;
public sealed class AuditQuery(EllamDbContext db) : IAuditQuery
{
    public async Task<PageResult<AuditEntry>> SourcePage(Guid sourceId, int page, int pageSize, CancellationToken ct)
    {
        var query = db.SourceReviewEvents.AsNoTracking().Where(x => x.SourceId == sourceId);
        var total = await query.CountAsync(ct);
        var events = await query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PageResult<AuditEntry>(events.Select(x => new AuditEntry(x.SourceId.ToString(), "Source", x.Action, x.Revision, x.ActorId, x.OccurredAt, AuditEvidenceSanitizer.SanitizeEvidence(x.Evidence))).ToList(), total, page, pageSize);
    }
    private const string Union = """
        SELECT [Id], CONVERT(nvarchar(450), [CampaignId]) AS [EntityId], N'Campaign' AS [Category], [Action], [Revision], [ActorId], [OccurredAt], CAST(NULL AS nvarchar(1000)) AS [Evidence] FROM [CampaignEvents]
        UNION ALL
        SELECT [Id], CONVERT(nvarchar(450), [SourceId]) AS [EntityId], N'Source' AS [Category], [Action], [Revision], [ActorId], [OccurredAt], [Evidence] FROM [SourceReviewEvents]
        UNION ALL
        SELECT [Id], [TargetUserId] AS [EntityId], N'Account' AS [Category], [Action], CAST(NULL AS int) AS [Revision], [ActorId], [OccurredAt], [Detail] AS [Evidence] FROM [AccountAuditEvents]
        UNION ALL
        SELECT [Id], CONVERT(nvarchar(450), [JobId]) AS [EntityId], N'Job' AS [Category], [Action], CAST(NULL AS int) AS [Revision], [ActorId], [OccurredAt], CAST(NULL AS nvarchar(1000)) AS [Evidence] FROM [JobReviewEvents]
        UNION ALL
        SELECT e.[Id], CONVERT(nvarchar(450), r.[CampaignId]) AS [EntityId], N'Delivery' AS [Category], e.[Action], r.[CampaignRevision] AS [Revision], e.[ActorId], e.[OccurredAt], e.[ErrorCode] AS [Evidence]
        FROM [CampaignRecipientEvents] e INNER JOIN [CampaignRecipients] r ON r.[Id] = e.[RecipientId]
        """;
    public async Task<PageResult<AuditEntry>> Page(int page, int pageSize, string search, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        if (close) await connection.OpenAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                WITH events AS ({Union})
                SELECT COUNT(*) FROM events WHERE CHARINDEX(@search, [Action]) > 0 OR CHARINDEX(@search, [ActorId]) > 0 OR CHARINDEX(@search, [EntityId]) > 0 OR @search = N'';
                WITH events AS ({Union})
                SELECT [EntityId], [Category], [Action], [Revision], [ActorId], [OccurredAt], [Evidence]
                FROM events WHERE CHARINDEX(@search, [Action]) > 0 OR CHARINDEX(@search, [ActorId]) > 0 OR CHARINDEX(@search, [EntityId]) > 0 OR @search = N''
                ORDER BY [OccurredAt] DESC, [Id] DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;
                """;
            command.Parameters.Add(new SqlParameter("@search", search));
            command.Parameters.Add(new SqlParameter("@offset", (page - 1) * pageSize));
            command.Parameters.Add(new SqlParameter("@size", pageSize));
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            var total = reader.GetInt32(0);
            await reader.NextResultAsync(ct);
            var items = new List<AuditEntry>();
            while (await reader.ReadAsync(ct)) items.Add(new AuditEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5), reader.IsDBNull(6) ? null : AuditEvidenceSanitizer.SanitizeEvidence(reader.GetString(6))));
            return new PageResult<AuditEntry>(items, total, page, pageSize);
        }
        finally { if (close) await connection.CloseAsync(); }
    }
    public async Task<IReadOnlyList<AuditEntry>> List(CancellationToken ct)
    {
        return (await Page(1, 100, "", ct)).Items;
    }
}

