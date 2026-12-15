using System.Data;
using Application;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// Scheduling is database-fenced across API instances. Each due schedule emits
// at most one observation; missed ticks are deliberately not replayed.
public sealed class DivarScheduleDispatcher(IServiceScopeFactory scopes, ILogger<DivarScheduleDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<EllamDbContext>();
                await DispatchOne(db, scope.ServiceProvider.GetRequiredService<IJobQueue>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError("Divar scheduling failed: {Type}", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    public static async Task<bool> DispatchOne(EllamDbContext db, IJobQueue queue, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // A crash or exhausted retries may terminate a job outside its handler.
        // Reconcile the index so operators never see a terminal job as pending.
        await db.Database.ExecuteSqlInterpolatedAsync($@"UPDATE TOP (100) i
            SET [Status] = {"NeedsReview"}, [LastErrorCode] = {"QUEUE_TERMINAL"}, [UpdatedAt] = SYSDATETIMEOFFSET()
            FROM [CrawlAdvertisementIndex] i INNER JOIN [QueuedJobs] q ON q.[Id] = i.[JobId]
            WHERE i.[Status] = {"Pending"} AND q.[Status] IN ({(int)Domain.QueuedJobStatus.DeadLetter}, {(int)Domain.QueuedJobStatus.NeedsReview}, {(int)Domain.QueuedJobStatus.Cancelled})", ct);
        var schedule = await db.CrawlSchedules.FromSqlRaw("SELECT TOP (1) * FROM [CrawlSchedules] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Enabled]=1 AND [NextRunAt] <= SYSDATETIMEOFFSET() ORDER BY [NextRunAt], [SourceId]").SingleOrDefaultAsync(ct);
        if (schedule is null) { await tx.CommitAsync(ct); return false; }
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(ct);
        var payload = $"{schedule.SourceId:N}:{schedule.Revision}";
        var active = await db.QueuedJobs.AsNoTracking().AnyAsync(x => x.Kind == DivarScheduledDiscovery.Kind && x.Payload == payload && (x.Status == Domain.QueuedJobStatus.Pending || x.Status == Domain.QueuedJobStatus.Leased), ct);
        if (!active)
        {
            var tick = schedule.NextRunAt!.Value.UtcTicks;
            await queue.EnqueueAsync(DivarScheduledDiscovery.Kind, $"{schedule.SourceId:N}:{schedule.Revision}:{tick}", payload, now, ct);
        }
        schedule.NextRunAt = now.AddSeconds(Math.Clamp(schedule.IntervalSeconds, 60, 86400));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true;
    }
}
