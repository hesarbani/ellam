using System.Data;
using System.Text.Json;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

// Payload contains identifiers and policy metadata only; never credentials or page contents.
public sealed record BusinessAiJob(Guid OrganizationId, string Url, BusinessAiAutomationSnapshot Policy);

public sealed class BusinessAiHandler(EllamDbContext db, IStoredPages pages, AiSettingsStore settingsStore) : IJobHandler
{
    public const string Kind = "business-ai-analysis";
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken ct)
    {
        BusinessAiJob? job;
        try { job = JsonSerializer.Deserialize<BusinessAiJob>(lease.Payload); }
        catch (JsonException) { return new(JobFailure.Permanent, "INVALID_PAYLOAD"); }
        if (job?.Policy is not null && !await SourceAccessGuard.IsPublic(db, job.Policy.SourceId, ct)) return new(JobFailure.Permanent, "SOURCE_ACCESS_NOT_READY");
        if (job?.Policy is null || job.OrganizationId == Guid.Empty || !await Current(job, ct)) return JobResult.Success();
        // A crash between committing observations and completing the lease must not bill another inference.
        if (await db.BusinessAiSuggestions.AsNoTracking().AnyAsync(x => x.JobId == lease.Id, ct)) return JobResult.Success();
        var source = await db.DiscoverySources.AsNoTracking().SingleAsync(x => x.Id == job.Policy.SourceId, ct);
        if (!CrawlHandler.TryCanonical(job.Url, source.BaseUrl, out var canonical) || canonical != job.Url) return new(JobFailure.Permanent, "INVALID_URL");
        try
        {
            var fetched = await pages.Read(source.Id, job.Url, ct);
            if (fetched.Observation.SourceUrl != job.Url || string.IsNullOrWhiteSpace(fetched.Content) || fetched.Content.Length > 24000) return new(JobFailure.Permanent, "INVALID_PAGE");
            // Re-read consent and settings immediately before the external network boundary.
            if (!await Current(job, ct)) return JobResult.Success();
            var settings = await settingsStore.GetForAnalysisAsync(ct);
            if (settings is null || settings.Provider != job.Policy.Provider || settings.Model != job.Policy.Model || !BusinessPageAiAnalyzer.IsProviderAllowed(settings, job.Policy.ExternalTransferAuthorized)) return JobResult.Success();
            var suggestions = await new BusinessPageAiAnalyzer(settingsStore).AnalyzeAsync(fetched.Content, settings, job.Policy.ExternalTransferAuthorized, ct);
            // Serialize final consent check and result insertion with policy updates; a revoked
            // policy or expired lease can never commit results from an in-flight request.
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var owns = await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct);
            if (!owns || !await Current(job, ct)) return JobResult.Success();
            var latestSettings = await settingsStore.GetForAnalysisAsync(ct);
            if (latestSettings is null || latestSettings.Provider != job.Policy.Provider || latestSettings.Model != job.Policy.Model || !BusinessPageAiAnalyzer.IsProviderAllowed(latestSettings, job.Policy.ExternalTransferAuthorized)) return JobResult.Success();
            var hash = CrawlHandler.Hash(fetched.Content);
            foreach (var item in suggestions)
                if (!await db.BusinessAiSuggestions.AnyAsync(x => x.JobId == lease.Id && x.Key == item.Key, ct))
                    db.BusinessAiSuggestions.Add(new BusinessAiSuggestion { OrganizationId = job.OrganizationId, SourceId = job.Policy.SourceId, JobId = lease.Id, PolicyRevision = job.Policy.PolicyRevision, Key = item.Key, Value = item.Value, Evidence = item.Evidence, SourceUrl = job.Url, ContentHash = hash, Provider = job.Policy.Provider, Model = job.Policy.Model });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return JobResult.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (BusinessPageAiException ex) { return new(ex.Retryable ? JobFailure.Retryable : JobFailure.Permanent, ex.Code); }
        catch (DiscoveryPreviewException) { return new(JobFailure.Permanent, "NO_INTERNAL_PAGE"); }
        catch (Exception ex) when (ex is DiscoveryPreviewException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException)
        { return new(JobFailure.Retryable, "AI_ANALYSIS_UNAVAILABLE"); }
    }

    private async Task<bool> Current(BusinessAiJob job, CancellationToken ct)
    {
        if (!await SourceAccessGuard.IsPublic(db, job.Policy.SourceId, ct)) return false;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.Policy.SourceId, ct);
        var policy = await db.BusinessAiAutomationSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == job.Policy.SourceId, ct);
        if (source is null || policy is null) return false;
        var state = new BusinessAiAutomationState(source.Id, source.Revision, policy.Revision, policy.Provider, policy.Model, source.Status == SourceReviewStatus.Approved, policy.Enabled, policy.ExternalTransferAuthorized);
        return BusinessAiAutomationPolicy.MayProcess(job.Policy, state) && await db.Organizations.AsNoTracking().AnyAsync(x => x.Id == job.OrganizationId && x.MergedIntoOrganizationId == null && x.SourceId == source.Id && x.SourceUrl == job.Url, ct);
    }
}
