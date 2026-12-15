using Application;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public sealed class JobReviews(EllamDbContext db) : IJobReviews
{
    public async Task<bool> AppendAsync(Guid jobId, string actorId, string action, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Review requires a transaction.");
        if (string.IsNullOrWhiteSpace(actorId) || actorId.Length > 450 || !JobReviewActions.IsValid(action)) throw new ArgumentException("Invalid review.");
        var id = Guid.NewGuid();
        // Conditional insertion takes an update lock while checking the status,
        // so a concurrently changed job cannot acquire a stale review event.
        return await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO [JobReviewEvents] ([Id], [JobId], [ActorId], [Action], [StatusAtReview], [OccurredAt])
            SELECT {id}, [Id], {actorId}, {action}, [Status], SYSDATETIMEOFFSET()
            FROM [QueuedJobs] WITH (UPDLOCK, HOLDLOCK)
            WHERE [Id]={jobId} AND [Status] IN ({(int)QueuedJobStatus.NeedsReview}, {(int)QueuedJobStatus.DeadLetter})", ct) == 1;
    }

    public async Task<PageResult<JobReviewSummary>> ListAsync(Guid jobId, int page, int pageSize, CancellationToken ct)
    {
        var query = db.JobReviewEvents.AsNoTracking().Where(x => x.JobId == jobId);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new JobReviewSummary(x.Id, x.ActorId, x.Action, x.StatusAtReview, x.OccurredAt)).ToListAsync(ct);
        return new PageResult<JobReviewSummary>(items, total, page, pageSize);
    }
}
