using Domain;
namespace Application;

public sealed record JobReviewSummary(Guid Id, string ActorId, string Action, QueuedJobStatus StatusAtReview, DateTimeOffset OccurredAt);
public interface IJobReviews
{
    // Caller must supply an active transaction and revalidate the actor in it.
    Task<bool> AppendAsync(Guid jobId, string actorId, string action, CancellationToken ct);
    Task<PageResult<JobReviewSummary>> ListAsync(Guid jobId, int page, int pageSize, CancellationToken ct);
}

public static class JobReviewActions
{
    public static bool IsValid(string? value) => value is "InvestigationStarted" or "AwaitingProvider" or "AwaitingEvidence" or "ClosedWithoutAction";
}
