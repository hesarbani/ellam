using System.Text.Json;
using Application;

namespace EllamAPI.BackgroundJobs;

// This coordinator serializes navigation in a source's private browser. Queue
// leases and quota reservations are the responsibility of the calling job.
public sealed class DivarContinuousSession : IAsyncDisposable
{
    private readonly Func<Guid, CancellationToken, Task<IDivarContinuousTransport>> start;
    private readonly SemaphoreSlim gate = new(1, 1);
    private IDivarContinuousTransport? connection;
    private Guid source;
    private string? listing;
    private bool onAd;

    public DivarContinuousSession(IConfiguration config, IWebHostEnvironment environment)
        : this(async (source, ct) => await DivarContinuousConnection.StartAsync(config, environment, source, ct)) { }

    public DivarContinuousSession(Func<Guid, CancellationToken, Task<IDivarContinuousTransport>> start) => this.start = start;

    public async Task<(DivarListingObservation? Observation, string? Error)> ObserveListing(Guid sourceId, string url, CancellationToken ct, Func<CancellationToken, Task<bool>>? authorize = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (authorize is not null && !await authorize(ct)) throw new DivarObservationRevoked();
            var browser = await GetConnection(sourceId, ct);
            using var response = await browser.ExecuteAsync(onAd && listing == url ? "return" : "listing", url, false, ct);
            onAd = false;
            if (!DivarListingOutput.TryParse(response.RootElement.GetRawText(), out var result, out var error))
            {
                listing = null;
                error = ListingError(response.RootElement, error);
                await Reset();
                return (null, error);
            }
            listing = url;
            return (result, null);
        }
        catch (BrowserPreviewFailure e) { await Reset(); return (null, ListingError(e.Code)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { await Reset(); throw; }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or JsonException)
        { await Reset(); return (null, "LISTING_BROWSER_FAILED"); }
        finally { gate.Release(); }
    }

    public async Task<BrowserPreviewResult?> ObserveAdvertisement(Guid sourceId, string listingUrl, string adUrl, CancellationToken ct, Func<CancellationToken, Task<TimeSpan?>>? reserveContact = null, Func<CancellationToken, Task<bool>>? authorize = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (authorize is not null && !await authorize(ct)) throw new DivarObservationRevoked();
            var browser = await GetConnection(sourceId, ct);
            if (listing != listingUrl || onAd)
            {
                using var observed = await browser.ExecuteAsync(onAd && listing == listingUrl ? "return" : "listing", listingUrl, false, ct);
                onAd = false;
                if (!DivarListingOutput.TryParse(observed.RootElement.GetRawText(), out _, out var error))
                    throw new BrowserPreviewFailure(BrowserError(observed.RootElement, error));
                listing = listingUrl;
            }
            using (var preflight = await browser.ExecuteAsync("preflight", adUrl, false, ct))
            {
                var root = preflight.RootElement;
                if (BrowserSessions.SafeFailureCode(root) is { } failure) throw new BrowserPreviewFailure(failure);
                if (!root.TryGetProperty("status", out var preflightStatus) || preflightStatus.ValueKind != JsonValueKind.String || preflightStatus.GetString() != "completed" ||
                    !root.TryGetProperty("visible", out var visible) || visible.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new BrowserPreviewFailure("BROWSER_FETCH_FAILED");
                if (!visible.GetBoolean()) throw new BrowserPreviewFailure("CONTINUOUS_AD_NOT_VISIBLE");
            }
            if (reserveContact is not null && await reserveContact(ct) is { } retryAfter) throw new DivarContactDeferred(retryAfter);
            using var response = await browser.ExecuteAsync("ad", adUrl, true, ct);
            if (response.RootElement.TryGetProperty("status", out var status) && status.GetString() == "failed")
            {
                var code = response.RootElement.TryGetProperty("error_code", out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
                if (code == "CONTINUOUS_INVALID_NAVIGATION") throw new BrowserPreviewFailure("CONTINUOUS_AD_NOT_VISIBLE");
                throw new BrowserPreviewFailure(BrowserSessions.SafeFailureCode(response.RootElement) ?? "BROWSER_FETCH_FAILED");
            }
            var preview = BrowserSessions.ParsePreview(response.RootElement, adUrl, true);
            if (preview is null) { await Reset(); return null; }
            onAd = true;
            return preview;
        }
        catch (BrowserPreviewFailure e) when (e.Code == "CONTINUOUS_AD_NOT_VISIBLE") { listing = null; onAd = false; throw; }
        catch (DivarContactDeferred) { throw; }
        catch (BrowserPreviewFailure) { await Reset(); throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { await Reset(); throw; }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or JsonException)
        { await Reset(); throw new BrowserPreviewFailure("BROWSER_FETCH_FAILED"); }
        finally { gate.Release(); }
    }

    private async Task<IDivarContinuousTransport> GetConnection(Guid sourceId, CancellationToken ct)
    {
        if (connection is not null && source != sourceId) await Reset();
        if (connection is null) { connection = await start(sourceId, ct); source = sourceId; }
        return connection;
    }

    private async Task Reset()
    {
        var old = connection; connection = null; source = Guid.Empty; listing = null; onAd = false;
        if (old is not null) await old.DisposeAsync();
    }

    private static string ListingError(JsonElement root, string? fallback) => ListingError(BrowserSessions.SafeFailureCode(root) ?? fallback);
    private static string ListingError(string? code) => code switch
    {
        "BROWSER_ACCESS_CHALLENGE" => "LISTING_ACCESS_CHALLENGE", "BROWSER_AUTH_REQUIRED" => "LISTING_AUTH_REQUIRED",
        "BROWSER_ACCESS_DENIED" => "LISTING_ACCESS_DENIED", "BROWSER_RATE_LIMITED" => "LISTING_RATE_LIMITED",
        "BROWSER_REQUEST_BUDGET_EXHAUSTED" => "LISTING_REQUEST_BUDGET_EXHAUSTED",
        "BROWSER_SHARED_BUDGET_EXHAUSTED" => "LISTING_SHARED_BUDGET_EXHAUSTED",
        _ => code ?? "LISTING_BROWSER_FAILED"
    };
    private static string BrowserError(JsonElement root, string? fallback) => BrowserSessions.SafeFailureCode(root) ?? fallback switch
    {
        "LISTING_ACCESS_CHALLENGE" => "BROWSER_ACCESS_CHALLENGE", "LISTING_AUTH_REQUIRED" => "BROWSER_AUTH_REQUIRED",
        "LISTING_ACCESS_DENIED" => "BROWSER_ACCESS_DENIED", "LISTING_RATE_LIMITED" => "BROWSER_RATE_LIMITED",
        "LISTING_SHARED_BUDGET_EXHAUSTED" => "BROWSER_SHARED_BUDGET_EXHAUSTED",
        _ => "BROWSER_FETCH_FAILED"
    };

    public async Task ReleaseAsync(Guid sourceId, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { if (source == sourceId) await Reset(); }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync() { await gate.WaitAsync(); try { await Reset(); } finally { gate.Release(); } }
}

public sealed class DivarContactDeferred(TimeSpan retryAfter) : Exception("Contact quota is not available")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

public sealed class DivarObservationRevoked : Exception
{
    public DivarObservationRevoked() : base("The queued observation is no longer authorized") { }
}
