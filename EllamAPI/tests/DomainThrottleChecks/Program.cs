using System.Diagnostics;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Domain;

var name = "EllamDomainThrottle_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server=localhost;Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
try
{
    await using (var setup = new EllamDbContext(options)) await setup.Database.MigrateAsync();
    var watch = Stopwatch.StartNew();
    async Task<long> Reserve(string host)
    {
        await using var db = new EllamDbContext(options);
        await DomainRequestThrottle.WaitAsync(db, host, TimeSpan.FromMilliseconds(350), default);
        return watch.ElapsedMilliseconds;
    }
    var times = await Task.WhenAll(Reserve("example.com"), Reserve("EXAMPLE.COM"));
    Array.Sort(times);
    if (times[1] - times[0] < 250) throw new Exception("Concurrent same-host reservations overlapped.");
    await using (var next = new EllamDbContext(options))
    {
        var before = watch.ElapsedMilliseconds;
        await DomainRequestThrottle.WaitAsync(next, "example.com", TimeSpan.FromMilliseconds(350), default);
        if (watch.ElapsedMilliseconds - before < 200) throw new Exception("Reservation did not survive context restart.");
        using var cancel = new CancellationTokenSource(30);
        try { await DomainRequestThrottle.WaitAsync(next, "example.com", TimeSpan.FromSeconds(1), cancel.Token); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
    }
    var independent = await Task.WhenAll(Reserve("first.example"), Reserve("second.example"));
    if (Math.Abs(independent[1] - independent[0]) > 2000) throw new Exception("Independent hosts unexpectedly blocked.");
    await using (var db = new EllamDbContext(options))
    {
        var day = (await db.Database.SqlQueryRaw<DateTime>("SELECT CAST(SYSUTCDATETIME() AS date) AS [Value]").SingleAsync()).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var prefix = $"{DivarContactThrottle.Key}|{day}|";
        db.CrawlDomainThrottles.AddRange(Enumerable.Range(0, 20).Select(i => new CrawlDomainThrottle { Host = prefix + i, NextAllowedAt = DateTimeOffset.UtcNow.AddDays(2) }));
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().Build();
        if (!(await DivarContactThrottle.TryAcquireAsync(db, config, default)).Allowed) throw new Exception("Existing 20 daily attempts prevented the 21st.");
        if ((await DivarContactThrottle.TryAcquireAsync(db, config, default)).Allowed) throw new Exception("Contact requests were not paced one minute apart.");
        await db.CrawlDomainThrottles.Where(x => x.Host == DivarContactThrottle.Key).ExecuteDeleteAsync();
        db.CrawlDomainThrottles.AddRange(Enumerable.Range(21, 1419).Select(i => new CrawlDomainThrottle { Host = prefix + i, NextAllowedAt = DateTimeOffset.UtcNow.AddDays(2) }));
        await db.SaveChangesAsync();
        if ((await DivarContactThrottle.TryAcquireAsync(db, config, default)).Allowed) throw new Exception("Daily 1440 attempt limit was bypassed.");
    }
    Console.WriteLine("Domain throttle SQL checks passed: pacing, persistence, and daily contact limit.");
}
finally
{
    SqlConnection.ClearAllPools();
    await using var master = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
    await command.ExecuteNonQueryAsync();
}
