namespace EllamAPI.BackgroundJobs;

public interface IDivarAdRunner
{
    Task<BrowserPreviewResult?> Observe(Guid sourceId, string url, CancellationToken ct);
}

public sealed class DivarAdRunner(BrowserSessions sessions) : IDivarAdRunner
{
    public Task<BrowserPreviewResult?> Observe(Guid sourceId, string url, CancellationToken ct) => sessions.Preview(sourceId, url, true, ct);
}
