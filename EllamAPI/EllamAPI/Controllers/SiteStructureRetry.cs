using System.Data;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public enum SiteStructureRetryResult { Queued, AlreadyPending, NotFound, InvalidState, PolicyChanged, ProposalExists }

public static class SiteStructureRetry
{
    public static async Task<SiteStructureRetryResult> TryAsync(EllamDbContext db, AiSettingsStore settingsStore, Guid sourceId, Guid jobId, CancellationToken ct)
    {
        var settings = await settingsStore.GetForAnalysisAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        // Lock the row through the decision and update: simultaneous requests must
        // not reset a worker's lease or create another provider invocation.
        var row = await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={jobId}").SingleOrDefaultAsync(ct);
        var prefix = $"structure:{sourceId:N}:";
        if (row is null || row.Kind != SiteStructureHandler.Kind || !row.IdempotencyKey.StartsWith(prefix, StringComparison.Ordinal)) return SiteStructureRetryResult.NotFound;
        SiteStructureJob? payload;
        try { payload = JsonSerializer.Deserialize<SiteStructureJob>(row.Payload); }
        catch (JsonException) { return SiteStructureRetryResult.InvalidState; }
        if (payload?.Policy is null || payload.Policy.SourceId != sourceId) return SiteStructureRetryResult.InvalidState;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        var policy = await db.Set<SiteStructurePolicy>().AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (source is null || policy is null) return SiteStructureRetryResult.PolicyChanged;
        var state = new BusinessAiAutomationState(source.Id, source.Revision, policy.Revision, policy.Provider, policy.Model,
            source.Status == SourceReviewStatus.Approved, policy.Enabled, policy.ExternalTransferAuthorized);
        if (!BusinessAiAutomationPolicy.MayProcess(payload.Policy, state) || settings is null || settings.Provider != policy.Provider || settings.Model != policy.Model ||
            !BusinessPageAiAnalyzer.IsProviderAllowed(settings, policy.ExternalTransferAuthorized)) return SiteStructureRetryResult.PolicyChanged;
        if (await db.Set<SiteStructureProposal>().AsNoTracking().AnyAsync(x => x.JobId == jobId, ct)) return SiteStructureRetryResult.ProposalExists;
        if (row.Status == QueuedJobStatus.Pending) return SiteStructureRetryResult.AlreadyPending;
        if (row.Status != QueuedJobStatus.DeadLetter || row.LeaseToken is not null || row.LeaseExpiresAt is not null) return SiteStructureRetryResult.InvalidState;
        row.Status = QueuedJobStatus.Pending;
        row.Attempts = 0;
        row.AvailableAt = DateTimeOffset.UtcNow;
        row.LastErrorCode = null;
        row.CompletedAt = null;
        row.LeaseSafeToRetry = false;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return SiteStructureRetryResult.Queued;
    }
}
