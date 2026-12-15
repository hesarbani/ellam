using Domain;
namespace Application;

public sealed record JobSummary(Guid Id, string Kind, QueuedJobStatus Status, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset AvailableAt, DateTimeOffset? LeaseExpiresAt, DateTimeOffset? CompletedAt, string? LastErrorCode);
public interface IJobMonitoring
{
    Task<PageResult<JobSummary>> List(int page, int pageSize, string search, bool errorsOnly, CancellationToken ct);
}
