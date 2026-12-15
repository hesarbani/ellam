using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;

public sealed class JobMonitoring(EllamDbContext db) : IJobMonitoring
{
    public async Task<PageResult<JobSummary>> List(int page, int pageSize, string search, bool errorsOnly, CancellationToken ct)
    {
        var query = db.QueuedJobs.AsNoTracking().Where(job => job.Kind.Contains(search) || (job.LastErrorCode != null && job.LastErrorCode.Contains(search)));
        if (errorsOnly) query = query.Where(job => job.LastErrorCode != null || job.Status == QueuedJobStatus.DeadLetter || job.Status == QueuedJobStatus.NeedsReview);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(job => job.CreatedAt).ThenBy(job => job.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(job => new JobSummary(job.Id, job.Kind, job.Status, job.Attempts, job.CreatedAt, job.AvailableAt, job.LeaseExpiresAt, job.CompletedAt, job.LastErrorCode)).ToListAsync(ct);
        return new PageResult<JobSummary>(items, total, page, pageSize);
    }
}
