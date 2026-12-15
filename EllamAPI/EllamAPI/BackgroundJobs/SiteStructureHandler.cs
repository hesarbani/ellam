using System.Data;
using System.Text.Json;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public sealed record SiteStructureJob(string Url, BusinessAiAutomationSnapshot Policy, string? PageType = null, string? ScopePath = null);

// One combined analysis job per source/policy revision, queued after a reasonable
// number of pages are indexed. Call inside the caller's checkpoint transaction.
public static class SiteStructureEnqueue
{
    public static async Task<Guid?> TryEnqueueAsync(EllamDbContext db, Guid runId, DiscoverySource source, string url, CancellationToken ct, bool force = false)
    {
        var policy = await db.Set<SiteStructurePolicy>().AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == source.Id, ct);
        if (policy is null || !policy.Enabled || source.Status != SourceReviewStatus.Approved || !CrawlHandler.TryCanonical(url, source.BaseUrl, out var canonical) || canonical != url) return null;
        var parsed = new Uri(canonical); if (!string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment)) return null;
        var snapshot = new BusinessAiAutomationSnapshot(source.Id, source.Revision, policy.Revision, policy.Provider, policy.Model, policy.ExternalTransferAuthorized);
        var state = new BusinessAiAutomationState(source.Id, source.Revision, policy.Revision, policy.Provider, policy.Model, true, policy.Enabled, policy.ExternalTransferAuthorized);
        if (!BusinessAiAutomationPolicy.MayProcess(snapshot, state)) return null;
        // Avoid repeatedly loading hundreds of candidate URLs on every page.
        // The checkpoint transaction has not yet committed the current index row.
        var indexedCount = await db.IndexedSourcePages.AsNoTracking().CountAsync(x => x.SourceId == source.Id && (x.HttpStatus == null || x.HttpStatus >= 200 && x.HttpStatus < 300), ct);
        if (indexedCount < 15 || (!force && indexedCount % 15 != 0)) return null;
        // Jobs are isolated by observed page type and path. Unknown pages need
        // model classification and independent holdout validation before activation.
        var indexed = await db.IndexedSourcePages.AsNoTracking()
            .Where(x => x.SourceId == source.Id && (x.HttpStatus == null || x.HttpStatus >= 200 && x.HttpStatus < 300))
            .OrderByDescending(x => x.LastObservedAt).Select(x => new { x.Url, x.PageType }).Take(600).ToListAsync(ct);
        // Unknown pages use the same source-specific consent and provider policy
        // as known types; their model classification must pass holdout validation.
        var groups = indexed.Where(x => x.PageType is "BusinessDetail" or "Listing" or "Category" || x.PageType == null)
            .Where(x => CrawlHandler.TryCanonical(x.Url, source.BaseUrl, out var u) && u == x.Url && string.IsNullOrEmpty(new Uri(x.Url).Query))
            .Select(x => new { x.Url, PageType = x.PageType ?? "Unknown", Scope = FirstPath(x.Url) }).Where(x => x.Scope is not null)
            .GroupBy(x => new { x.PageType, x.Scope })
            .Where(x => x.Select(p => p.Url).Distinct(StringComparer.Ordinal).Count() >= 5)
            .OrderBy(x => x.Key.PageType).ThenBy(x => x.Key.Scope).ToArray();
        var keys = groups.Select(g => $"structure:{source.Id:N}:{policy.Revision}:v4:{g.Key.PageType}:{CrawlHandler.Hash(g.Key.Scope!)}").ToArray();
        var existingJobs = await db.QueuedJobs.AsNoTracking().Where(x => x.Kind == SiteStructureHandler.Kind && keys.Contains(x.IdempotencyKey))
            .Select(x => new { x.Id, x.IdempotencyKey }).ToDictionaryAsync(x => x.IdempotencyKey, x => x.Id, ct);
        Guid? first = null;
        var added = 0;
        foreach (var group in groups)
        {
            var key = $"structure:{source.Id:N}:{policy.Revision}:v4:{group.Key.PageType}:{CrawlHandler.Hash(group.Key.Scope!)}";
            if (existingJobs.TryGetValue(key, out var existing)) { first ??= existing; continue; }
            // Limit each checkpoint transaction, while allowing subsequent
            // checkpoints to reach groups beyond the first batch.
            if (added >= 20) continue;
            var id = await new SqlJobQueue(db).EnqueueAsync(SiteStructureHandler.Kind, key,
                JsonSerializer.Serialize(new SiteStructureJob(group.First().Url, snapshot, group.Key.PageType, group.Key.Scope)), DateTimeOffset.UtcNow, ct);
            added++;
            first ??= id;
        }
        return first;
    }

    private static string? FirstPath(string url)
    {
        var parts = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : "/" + parts[0];
    }
}

public sealed class SiteStructureHandler(EllamDbContext db, IDiscoveryPreview preview, AiSettingsStore settingsStore, WebsiteStructureAiAnalyzer? analyzer = null, IConfiguration? configuration = null) : IJobHandler
{
    public const string Kind = "site-structure-analysis";
    public async Task<JobResult> HandleAsync(JobLease lease, CancellationToken ct)
    {
        SiteStructureJob? job;
        try { job = JsonSerializer.Deserialize<SiteStructureJob>(lease.Payload); } catch (JsonException) { return new(JobFailure.Permanent, "INVALID_PAYLOAD"); }
        if (job?.Policy is not null && !await SourceAccessGuard.IsPublic(db, job.Policy.SourceId, ct)) return new(JobFailure.Permanent, "SOURCE_ACCESS_NOT_READY");
        if (job?.Policy is null || !await Current(job, ct)) return JobResult.Success();
        // A worker may have persisted the proposal and crashed before completing the job.
        // Reuse that result rather than fetching the page and charging the provider again.
        if (await db.Set<SiteStructureProposal>().AsNoTracking().AnyAsync(x => x.JobId == lease.Id, ct)) return JobResult.Success();
        var source = await db.DiscoverySources.AsNoTracking().SingleAsync(x => x.Id == job.Policy.SourceId, ct);
        if (!CrawlHandler.TryCanonical(job.Url, source.BaseUrl, out var canonical) || canonical != job.Url || !string.IsNullOrEmpty(new Uri(canonical).Query)) return new(JobFailure.Permanent, "INVALID_URL");
        try
        {
            // Select across known page types, then analyze the structures together in
            // one provider request. Never send text, form values, or raw page HTML.
            var candidates = await db.IndexedSourcePages.AsNoTracking()
                .Where(x => x.SourceId == source.Id && (x.HttpStatus == null || x.HttpStatus >= 200 && x.HttpStatus < 300))
                .Where(x => job.PageType == null || (job.PageType == "Unknown" ? x.PageType == null : x.PageType == job.PageType))
                .OrderByDescending(x => x.PageType == "BusinessDetail").ThenByDescending(x => x.LastObservedAt)
                .Select(x => x.Url).Take(600).ToListAsync(ct);
            var urls = candidates.Prepend(job.Url).Distinct(StringComparer.Ordinal).Where(x => CrawlHandler.TryCanonical(x, source.BaseUrl, out var u) && u == x && string.IsNullOrEmpty(new Uri(x).Query))
                .Where(x => job.ScopePath is null || InScope(x, job.ScopePath)).Take(job.Policy.Provider == "OpenAICompatible" ? 5 : 30).ToArray();
            var samples = new List<WebsiteStructureSample>();
            foreach (var url in urls)
            {
                if (!await Current(job, ct)) return JobResult.Success();
                if (configuration is not null)
                {
                    var host = new Uri(source.BaseUrl).IdnHost;
                    await DomainRequestThrottle.WaitAsync(db, host, TimeSpan.FromSeconds(CrawlHandler.RequestIntervalSeconds(configuration, host)), ct);
                    if (!await Current(job, ct)) return JobResult.Success();
                }
                try
                {
                    var fetched = await preview.FetchForStructure(url, new Uri(source.BaseUrl).IdnHost, ct);
                    if (fetched.Observation.SourceUrl != url || fetched.HtmlSample.Length > 24000 || fetched.JsonLdSample.Length > 24000) continue;
                    var htmlLimit = job.Policy.Provider == "OpenAICompatible" ? 1000 : 3000;
                    var html = fetched.HtmlSample.Length <= htmlLimit ? fetched.HtmlSample : fetched.HtmlSample[..(htmlLimit / 2)] + "\n" + fetched.HtmlSample[^(htmlLimit / 2)..];
                    var jsonLimit = job.Policy.Provider == "OpenAICompatible" ? 1000 : 2000;
                    var json = fetched.JsonLdSample.Length <= jsonLimit ? fetched.JsonLdSample : "";
                    if (!string.IsNullOrWhiteSpace(html) || !string.IsNullOrWhiteSpace(json)) samples.Add(new(url, html, json));
                }
                catch (DiscoveryPreviewException ex) when (ex.HttpStatus is 403 or 429) { return new(JobFailure.Permanent, $"SOURCE_HTTP_{ex.HttpStatus}"); }
                catch (DiscoveryPreviewException) { /* A single inaccessible page must not abort the batch. */ }
            }
            if (samples.Count == 0) return new(JobFailure.Permanent, "NO_STRUCTURE_SAMPLE");
            if (!await Current(job, ct)) return JobResult.Success();
            var settings = await settingsStore.GetForAnalysisAsync(ct);
            if (settings is null || settings.Provider != job.Policy.Provider || settings.Model != job.Policy.Model || !BusinessPageAiAnalyzer.IsProviderAllowed(settings, job.Policy.ExternalTransferAuthorized)) return JobResult.Success();
            var profileUrl = job.ScopePath is null ? CommonSampleUrl(job.Url, samples) : new Uri(source.BaseUrl).GetLeftPart(UriPartial.Authority) + job.ScopePath;
            if (new Uri(profileUrl).AbsolutePath == "/") return new(JobFailure.Permanent, "NO_COMMON_DETAIL_PATH");
            // Do not mix unrelated listing and detail structures in one prompt:
            // evidence is accepted only from the chosen profile scope.
            var scopePath = new Uri(profileUrl).AbsolutePath.TrimEnd('/');
            var scopedSamples = samples.Where(x => { var path = new Uri(x.PageUrl).AbsolutePath; return path == scopePath || path.StartsWith(scopePath + "/", StringComparison.Ordinal); }).ToArray();
            if (scopedSamples.Length == 0) return new(JobFailure.Permanent, "NO_STRUCTURE_SAMPLE");
            // Pages withheld from the model provide independent holdout evidence.
            var trainingSamples = scopedSamples.Length >= 4 ? scopedSamples.Take(scopedSamples.Length - 3).ToArray() : scopedSamples;
            var holdoutSamples = scopedSamples.Length >= 4 ? scopedSamples.TakeLast(3).ToArray() : [];
            var analysis = await (analyzer ?? new WebsiteStructureAiAnalyzer()).AnalyzeBatchAsync(profileUrl, trainingSamples, settings, job.Policy.ExternalTransferAuthorized, ct, job.PageType);
            if (analysis.Evidence.Count == 0) return new(JobFailure.Permanent, "NO_STRUCTURE_FIELDS");
            // A model's classification is only a candidate: approval still
            // requires independent observations of three withheld pages below.
            var effectivePageType = job.PageType == "Unknown" ? analysis.PageType : job.PageType;
            if (job.PageType == "Unknown" && effectivePageType is not ("Listing" or "Category" or "BusinessDetail"))
                return new(JobFailure.Permanent, "STRUCTURE_AI_PAGE_TYPE_UNKNOWN");
            // Validate locally against independently extracted business details.
            // Structural redactions alone cannot establish that a selector means "name" or "phone".
            var validationProfile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = job.Policy.SourceRevision, RulesJson = analysis.RulesJson };
            var observations = new List<PreviewObservation>();
            foreach (var sample in holdoutSamples.Where(x => WebsiteProfileExecutor.HasSpecificPageScope(validationProfile, x.PageUrl)).Take(10))
            {
                if (!await Current(job, ct)) return JobResult.Success();
                if (configuration is not null)
                {
                    var host = new Uri(source.BaseUrl).IdnHost;
                    await DomainRequestThrottle.WaitAsync(db, host, TimeSpan.FromSeconds(CrawlHandler.RequestIntervalSeconds(configuration, host)), ct);
                    if (!await Current(job, ct)) return JobResult.Success();
                }
                try { observations.Add(await preview.FetchForProfile(sample.PageUrl, new Uri(source.BaseUrl).IdnHost, effectivePageType is "Listing" or "Category", analysis.RulesJson, ct)); }
                catch (DiscoveryPreviewException ex) when (ex.HttpStatus is 403 or 429) { return new(JobFailure.Permanent, $"SOURCE_HTTP_{ex.HttpStatus}"); }
                catch (DiscoveryPreviewException) { /* Insufficient independent evidence leaves the proposal inactive. */ }
            }
            // Listing cards are not labelled as such on many real websites. The
            // selector is only a hypothesis: fetch a small bounded set of its
            // destinations without any profile and require the ordinary extractor
            // to identify each destination as a business independently. These
            // extra witnesses are used solely for validation, never for category
            // assignment or persisted as crawler output.
            var destinationLimitExceeded = false;
            if (effectivePageType == "Listing")
            {
                var targets = observations.Where(x => !x.IsBusinessDetail && (x.CategoryListingLinks?.Length ?? 0) == 0)
                    .SelectMany(x => x.ProfileLinkValues is not null && x.ProfileLinkValues.TryGetValue("detail_link", out var links) ? links : [])
                    .Select(x => x.Url).Distinct(StringComparer.Ordinal).ToArray();
                destinationLimitExceeded = targets.Length > 30;
                if (targets.Length is > 0 and <= 30)
                {
                    var verified = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var target in targets)
                    {
                        if (!CrawlHandler.TryCanonical(target, source.BaseUrl, out var safe) || safe != target) continue;
                        if (!await Current(job, ct)) return JobResult.Success();
                        if (configuration is not null)
                            await DomainRequestThrottle.WaitAsync(db, new Uri(source.BaseUrl).IdnHost, TimeSpan.FromSeconds(CrawlHandler.RequestIntervalSeconds(configuration, new Uri(source.BaseUrl).IdnHost)), ct);
                        if (!await Current(job, ct)) return JobResult.Success();
                        try
                        {
                            var detail = await preview.Fetch(target, new Uri(source.BaseUrl).IdnHost, ct);
                            if (detail.SourceUrl == target && detail.IsBusinessDetail && !string.IsNullOrWhiteSpace(detail.BusinessName)) verified.Add(target);
                        }
                        catch (DiscoveryPreviewException ex) when (ex.HttpStatus is 403 or 429) { return new(JobFailure.Permanent, $"SOURCE_HTTP_{ex.HttpStatus}"); }
                        catch (DiscoveryPreviewException) { /* An unverifiable destination cannot activate a proposal. */ }
                    }
                    for (var i = 0; i < observations.Count; i++)
                    {
                        var observation = observations[i];
                        if (observation.IsBusinessDetail || (observation.CategoryListingLinks?.Length ?? 0) > 0 || observation.ProfileLinkValues is null || !observation.ProfileLinkValues.TryGetValue("detail_link", out var links)) continue;
                        var witnesses = links.Where(x => verified.Contains(x.Url)).Select(x => new PreviewCategoryListingLink(x.Url)).ToArray();
                        if (witnesses.Length > 0) observations[i] = observation with { CategoryListingLinks = witnesses };
                    }
                }
            }
            var validation = effectivePageType is "Listing" or "Category"
                ? SiteStructureValidation.EvaluateLinks(validationProfile, source, observations)
                : SiteStructureValidation.Evaluate(validationProfile, source, observations);
            if (destinationLimitExceeded && validation.Code is "PAGE_TYPE_UNVERIFIABLE" or "FIELD_UNVERIFIABLE")
                validation = validation with { Code = "VALIDATION_DESTINATION_LIMIT" };
            var validated = validation.Validated;
            var evidence = JsonSerializer.Serialize(analysis.Evidence);
            if (evidence.Length > 24000) return new(JobFailure.Permanent, "EVIDENCE_TOO_LARGE");
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var owns = await db.QueuedJobs.FromSqlInterpolated($"SELECT * FROM [QueuedJobs] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()").AsNoTracking().AnyAsync(ct);
            if (!owns || !await Current(job, ct)) return JobResult.Success();
            var currentSettings = await settingsStore.GetForAnalysisAsync(ct);
            if (currentSettings is null || currentSettings.Provider != job.Policy.Provider || currentSettings.Model != job.Policy.Model || !BusinessPageAiAnalyzer.IsProviderAllowed(currentSettings, job.Policy.ExternalTransferAuthorized)) return JobResult.Success();
            if (await db.Set<SiteStructureProposal>().AnyAsync(x => x.JobId == lease.Id, ct)) { await tx.CommitAsync(ct); return JobResult.Success(); }
            var latest = await db.Set<WebsiteProfileVersion>().Where(x => x.SourceId == source.Id).Select(x => (int?)x.Version).MaxAsync(ct) ?? 0;
            if (latest == int.MaxValue) return new(JobFailure.Permanent, "PROFILE_VERSION_LIMIT");
            var scopeKey = WebsiteProfileScope.Key(analysis.RulesJson);
            var activeProfiles = await db.Set<WebsiteProfileVersion>().Where(x => x.SourceId == source.Id && x.IsActive).ToListAsync(ct);
            // Stale profiles cannot execute against the current source revision,
            // but their active flag otherwise occupies the unique scope index.
            // Preserve their versions and retire them only when replacing them
            // with an independently validated proposal in the same scope.
            if (validated)
            {
                foreach (var old in activeProfiles.Where(x => x.SourceRevision != source.Revision && WebsiteProfileRules.IsValid(x.RulesJson) && WebsiteProfileScope.Key(x.RulesJson) == scopeKey)) old.IsActive = false;
                if (activeProfiles.Any(x => !x.IsActive)) await db.SaveChangesAsync(ct);
            }
            // Older versions stored only the URL prefix. Upgrade each active
            // key transactionally before inserting a type-specific key.
            foreach (var old in activeProfiles.Where(x => x.IsActive && WebsiteProfileRules.IsValid(x.RulesJson)))
            {
                var canonicalKey = WebsiteProfileScope.Key(old.RulesJson);
                if (old.ScopeKey != canonicalKey) old.ScopeKey = canonicalKey;
            }
            await db.SaveChangesAsync(ct);
            var activeExists = activeProfiles.Any(x => x.IsActive && WebsiteProfileRules.IsValid(x.RulesJson) && WebsiteProfileScope.Key(x.RulesJson) == scopeKey);
            var profile = new WebsiteProfileVersion { SourceId = source.Id, SourceRevision = job.Policy.SourceRevision, Version = latest + 1, ScopeKey = scopeKey, RulesJson = analysis.RulesJson, CreatedBy = "system:site-structure-ai" };
            if (validated && !activeExists) { profile.IsActive = true; profile.ApprovedBy = "system:site-structure-validation"; profile.ApprovedAt = DateTimeOffset.UtcNow; }
            db.Set<WebsiteProfileVersion>().Add(profile);
            db.Set<SiteStructureProposal>().Add(new SiteStructureProposal { JobId = lease.Id, SourceId = source.Id, ProfileId = profile.Id, SourceUrl = job.Url, PolicyRevision = job.Policy.PolicyRevision, EvidenceJson = evidence, SampleHash = CrawlHandler.Hash(JsonSerializer.Serialize(trainingSamples)), Provider = job.Policy.Provider, Model = job.Policy.Model, PageType = effectivePageType ?? "Legacy", ValidationCode = validation.Code, ValidationSampleCount = validation.SampleCount, ValidationConfirmedCount = validation.ConfirmedCount });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return JobResult.Success();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SiteStructureAiException ex)
        {
            // Fixed codes and numeric HTTP statuses only; never persist response bodies, keys or prompts.
            var permanent = ex.Code is "STRUCTURE_AI_PAGE_TYPE_UNKNOWN" or "STRUCTURE_AI_INVALID_OUTPUT" or "STRUCTURE_AI_MALFORMED_JSON" or "STRUCTURE_AI_MISSING_FIELD" or "STRUCTURE_AI_INVALID_SHAPE" or "STRUCTURE_AI_INVALID_FIELD_COUNT" or "STRUCTURE_AI_AMBIGUOUS_FIELDS" or "NO_STRUCTURE_FIELDS" or "STRUCTURE_AI_INVALID_EVIDENCE" or "STRUCTURE_AI_INVALID_RULE" or "STRUCTURE_AI_HTTP_400" or "STRUCTURE_AI_HTTP_401" or "STRUCTURE_AI_HTTP_403" or "STRUCTURE_AI_HTTP_404" or "STRUCTURE_AI_HTTP_422";
            return new(permanent ? JobFailure.Permanent : JobFailure.Retryable, ex.Code);
        }
        catch (BusinessPageAiException) { return new(JobFailure.Permanent, "STRUCTURE_AI_INPUT_INVALID"); }
        catch (InvalidOperationException) { return new(JobFailure.Retryable, "STRUCTURE_AI_INVALID_OPERATION"); }
        catch (Exception ex) when (ex is DiscoveryPreviewException or IOException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException) { return new(JobFailure.Retryable, "STRUCTURE_ANALYSIS_UNAVAILABLE"); }
    }
    private static bool InScope(string url, string scope)
    {
        var path = new Uri(url).AbsolutePath;
        return scope.StartsWith('/') && scope.Length > 1 && (path == scope || path.StartsWith(scope + "/", StringComparison.Ordinal));
    }
    private async Task<bool> Current(SiteStructureJob job, CancellationToken ct)
    {
        if (!await SourceAccessGuard.IsPublic(db, job.Policy.SourceId, ct)) return false;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == job.Policy.SourceId, ct);
        var policy = await db.Set<SiteStructurePolicy>().AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == job.Policy.SourceId, ct);
        return source is not null && policy is not null && BusinessAiAutomationPolicy.MayProcess(job.Policy, new(source.Id, source.Revision, policy.Revision, policy.Provider, policy.Model, source.Status == SourceReviewStatus.Approved, policy.Enabled, policy.ExternalTransferAuthorized));
    }

    // Never generalize the generated draft to the whole domain. At least two
    // distinct pages must share a non-root path segment; otherwise restrict it
    // to the original sampled page. Human review still remains mandatory.
    internal static string CommonSampleUrl(string fallback, IReadOnlyList<WebsiteStructureSample> samples)
    {
        var groups = samples.Select(x => new { Sample = x, Uri = new Uri(x.PageUrl) }).Where(x => x.Uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length >= 2)
            .GroupBy(x => "/" + x.Uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[0], StringComparer.Ordinal)
            .Where(x => x.Select(u => u.Uri.AbsolutePath).Distinct(StringComparer.Ordinal).Count() >= 2)
            .OrderByDescending(x => x.Count(u => HasBusinessType(u.Sample.JsonLd))).ThenByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault();
        if (groups is null) return fallback;
        var root = groups.First().Uri;
        return root.GetLeftPart(UriPartial.Authority) + groups.Key;
    }

    private static bool HasBusinessType(string json)
    {
        try { using var doc = JsonDocument.Parse(json); return HasBusinessType(doc.RootElement); }
        catch (JsonException) { return false; }
    }
    private static bool HasBusinessType(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Array) return item.EnumerateArray().Any(HasBusinessType);
        if (item.ValueKind != JsonValueKind.Object) return false;
        if (item.TryGetProperty("@type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() is { } name && (name is "LocalBusiness" or "Organization" or "MedicalBusiness" or "MedicalClinic" or "Physician" || name.EndsWith("Restaurant", StringComparison.Ordinal))) return true;
        return item.EnumerateObject().Any(x => HasBusinessType(x.Value));
    }
}




