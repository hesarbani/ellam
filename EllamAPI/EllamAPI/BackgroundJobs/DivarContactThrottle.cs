using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// Shared across browser preview and any future contact worker; a reservation is
// charged before the request even when the remote call subsequently fails.
public static class DivarContactThrottle
{
    public const string Key = "divar.ir|contact";

    public static async Task<(bool Allowed, TimeSpan RetryAfter)> TryAcquireAsync(EllamDbContext db, IConfiguration config, CancellationToken ct)
    {
        var interval = Math.Clamp(config.GetValue<int?>("Crawl:DivarContactIntervalSeconds") ?? 60, 60, 3600);
        var remaining = await DomainRequestThrottle.TryReserveAsync(db, Key, TimeSpan.FromSeconds(interval), ct);
        if (remaining > TimeSpan.Zero) return (false, remaining);
        var today = await db.Database.SqlQueryRaw<DateTime>("SELECT CAST(SYSUTCDATETIME() AS date) AS [Value]").SingleAsync(ct);
        var day = today.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var maxPerDay = Math.Clamp(config.GetValue<int?>("Crawl:DivarContactDailyLimit") ?? 1440, 1, 1440);
        var prefix = $"{Key}|{day}|";
        // Avoid one SQL transaction for every previously consumed slot. Existing
        // slots remain valid across upgrades, and TryReserveAsync resolves races.
        var used = (await db.CrawlDomainThrottles.AsNoTracking()
            .Where(x => x.Host.StartsWith(prefix))
            .Select(x => x.Host).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        for (var slot = 0; slot < maxPerDay; slot++)
            if (!used.Contains($"{prefix}{slot}") && await DomainRequestThrottle.TryReserveAsync(db, $"{prefix}{slot}", TimeSpan.FromDays(2), ct) == TimeSpan.Zero)
                return (true, TimeSpan.Zero);
        return (false, TimeSpan.FromHours(1));
    }

    public static Task DeferAsync(EllamDbContext db, CancellationToken ct) =>
        DomainRequestThrottle.DeferAsync(db, Key, TimeSpan.FromHours(1), ct);
}
