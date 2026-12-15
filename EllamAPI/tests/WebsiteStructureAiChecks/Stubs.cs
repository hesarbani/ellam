namespace EllamAPI;
public sealed record AiConnectionSettings(string Provider, string Model, string? ApiKey, string? LocalAddress);
public sealed class AiSettingsStore { public Task<AiConnectionSettings?> GetForAnalysisAsync(CancellationToken ct) => Task.FromResult<AiConnectionSettings?>(null); }
