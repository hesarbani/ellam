using System.Data;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// A reservation survives crashes and serializes request starts for a host across
// workers and API instances sharing SQL. No network request is made in the lock.
public static class DomainRequestThrottle
{
    // A server-directed hold must reject manual requests too, without occupying
    // a worker or confusing the hold with the normal request spacing.
    public static string RetryKey(string host) => "retry:" + Convert.ToHexStringLower(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(host.TrimEnd('.').ToLowerInvariant())));

    public static async Task RetryPolicyAsync(EllamDbContext db, string host, int? seconds, CancellationToken ct)
    {
        var key = RetryKey(host);
        if (seconds is > 0)
        {
            await DeferAsync(db, key, TimeSpan.FromSeconds(seconds.Value), ct);
            return;
        }
        var blocked = await db.Database.SqlQuery<int>($"SELECT 1 AS [Value] FROM [CrawlDomainThrottles] WHERE [Host]={key} AND [NextAllowedAt]>SYSDATETIMEOFFSET()").AnyAsync(ct);
        if (blocked) throw new Application.DiscoveryPreviewException("مهلت انتظار تعیین‌شده توسط منبع هنوز تمام نشده است.", 429, "SOURCE_RETRY_AFTER");
    }

    public static async Task DeferAsync(EllamDbContext db, string key, TimeSpan duration, CancellationToken ct)
    {
        key = key.TrimEnd('.').ToLowerInvariant();
        if (key.Length is < 1 or > 253 || duration <= TimeSpan.Zero) throw new ArgumentException("Invalid throttle deferral");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var entry = await db.CrawlDomainThrottles.FromSqlInterpolated($"SELECT * FROM [CrawlDomainThrottles] WITH (UPDLOCK,HOLDLOCK) WHERE [Host]={key}").AsNoTracking().SingleOrDefaultAsync(ct);
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
        var next = now.Add(duration);
        if (entry is null) await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [CrawlDomainThrottles] ([Host],[NextAllowedAt]) VALUES ({key},{next})", ct);
        else if (entry.NextAllowedAt < next) await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [CrawlDomainThrottles] SET [NextAllowedAt]={next} WHERE [Host]={key}", ct);
        await tx.CommitAsync(ct);
    }

    // Interactive requests must not keep an HTTP request open while waiting.
    // The reservation is shared by every process using the same database.
    public static async Task<TimeSpan> TryReserveAsync(EllamDbContext db, string key, TimeSpan interval, CancellationToken ct)
    {
        key = key.TrimEnd('.').ToLowerInvariant();
        if (key.Length is < 1 or > 253 || interval <= TimeSpan.Zero) throw new ArgumentException("Invalid throttle reservation");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var entry = await db.CrawlDomainThrottles.FromSqlInterpolated($"SELECT * FROM [CrawlDomainThrottles] WITH (UPDLOCK,HOLDLOCK) WHERE [Host]={key}").AsNoTracking().SingleOrDefaultAsync(ct);
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
        var remaining = entry is null ? TimeSpan.Zero : entry.NextAllowedAt - now;
        if (remaining <= TimeSpan.Zero)
        {
            var next = now.Add(interval);
            if (entry is null) await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [CrawlDomainThrottles] ([Host],[NextAllowedAt]) VALUES ({key},{next})", ct);
            else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [CrawlDomainThrottles] SET [NextAllowedAt]={next} WHERE [Host]={key}", ct);
        }
        await tx.CommitAsync(ct);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public static async Task WaitAsync(EllamDbContext db, string host, TimeSpan interval, CancellationToken ct)
    {
        if (interval <= TimeSpan.Zero) return;
        host = host.TrimEnd('.').ToLowerInvariant();
        if (host.Length is < 1 or > 253) throw new ArgumentException("Invalid host", nameof(host));
        while (true)
        {
            TimeSpan delay;
            await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
            {
                var entry = await db.CrawlDomainThrottles.FromSqlInterpolated($"SELECT * FROM [CrawlDomainThrottles] WITH (UPDLOCK,HOLDLOCK) WHERE [Host]={host}").AsNoTracking().SingleOrDefaultAsync(ct);
                // Use SQL's clock so workers on different hosts agree on deadlines.
                var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
                delay = entry is null ? TimeSpan.Zero : entry.NextAllowedAt - now;
                if (delay <= TimeSpan.Zero)
                {
                    var next = now.Add(interval);
                    if (entry is null) await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [CrawlDomainThrottles] ([Host],[NextAllowedAt]) VALUES ({host},{next})", ct);
                    else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [CrawlDomainThrottles] SET [NextAllowedAt]={next} WHERE [Host]={host}", ct);
                }
                await tx.CommitAsync(ct);
            }
            if (delay <= TimeSpan.Zero) return;
            await Task.Delay(delay, ct);
        }
    }
}
