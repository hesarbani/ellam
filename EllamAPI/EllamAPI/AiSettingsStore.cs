using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;

namespace EllamAPI;

// The service account must have a loaded Windows user profile and exclusive
// access to this directory. DPAPI CurrentUser binds ciphertext to that account.
public sealed class AiSettingsStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ellam.AiSettings.v1");
    private readonly string path;

    public AiSettingsStore(IConfiguration configuration)
    {
        var directory = configuration["AiSettings:Directory"];
        if (string.IsNullOrWhiteSpace(directory))
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ellam", "Secrets");
        if (!Path.IsPathFullyQualified(directory)) throw new InvalidOperationException("AiSettings:Directory must be an absolute path.");
        path = Path.Combine(directory, "ai-settings.bin");
    }

    public async Task<AiConnectionSettings?> GetForAnalysisAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try {
            var stored = await ReadAsync(ct);
            return BusinessPageAiAnalyzer.IsProviderAllowed(stored, false) ? stored : null;
        }
        finally { Gate.Release(); }
    }

    public async Task<AiSettingsView> SaveAsync(AiSettingsInput input, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AI settings require Windows DPAPI.");
        if (input.Provider is not ("Ollama" or "OpenAICompatible") || string.IsNullOrWhiteSpace(input.Model) || input.Model.Length > 128 ||
            input.Model.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.' && (input.Provider == "OpenAI" || (c != ':' && c != '/'))))
            throw new ArgumentException("ارائه‌دهنده یا نام مدل معتبر نیست.");
        if (input.ApiKey is not null && (input.ApiKey.Length is < 1 or > 512 || input.ApiKey.Any(c => c <= 32 || c >= 127)))
            throw new ArgumentException("کلید API معتبر نیست.");
        string? localAddress = null;
        if (input.Provider is "Ollama" or "OpenAICompatible") {
            if (!IPAddress.TryParse(input.LocalIp, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || input.LocalPort is null or < 1 or > 65535)
                throw new ArgumentException("نشانی IPv4 و پورت معتبر لازم است.");
            var b = ip.GetAddressBytes();
            if (!(b[0] == 127 || b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168))
                throw new ArgumentException("فقط نشانی خصوصی شبکه یا لوکال مجاز است.");
            localAddress = $"http://{ip}:{input.LocalPort}" + (input.Provider == "OpenAICompatible" ? "/v1" : "");
        }
        var embedding = string.IsNullOrWhiteSpace(input.EmbeddingModel) ? null : input.EmbeddingModel.Trim();
        if (embedding != null && (input.Provider != "Ollama" || localAddress == null ||
            !new Uri(localAddress).IsLoopback || embedding.Length > 128 ||
            embedding.Any(c => !char.IsAsciiLetterOrDigit(c) && !"._-:/".Contains(c)) ||
            embedding.Contains("cloud", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("برای جستجوی معنایی یک مدل محلی Ollama روی همین سرور انتخاب کنید.");
        await Gate.WaitAsync(ct);
        try
        {
            var existing = await ReadAsync(ct);
            var sameEndpoint = existing?.Provider == input.Provider && existing?.LocalAddress == localAddress;
            var key = input.Provider is "OpenAI" or "OpenAICompatible" ? input.ApiKey ?? (sameEndpoint ? existing?.ApiKey : null) : null;
            if (input.Provider == "OpenAI" && key is null) throw new ArgumentException("کلید API لازم است.");
            var settings = new AiConnectionSettings(input.Provider, input.Model, key, localAddress, embedding);
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(settings);
            byte[] ciphertext;
            try { ciphertext = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(temporary, ciphertext, ct);
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return new AiSettingsView(settings.Provider, settings.Model, settings.ApiKey is not null, input.LocalIp, input.LocalPort, embedding);
        }
        finally { Gate.Release(); }
    }

    public async Task DeleteAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { File.Delete(path); }
        finally { Gate.Release(); }
    }

    private async Task<AiConnectionSettings?> ReadAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AI settings require Windows DPAPI.");
        if (!File.Exists(path)) return null;
        var info = new FileInfo(path);
        if (info.Length > 8192) throw new InvalidDataException("Invalid AI settings file.");
        var cipher = await File.ReadAllBytesAsync(path, ct);
        var plaintext = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<AiConnectionSettings>(plaintext) ?? throw new InvalidDataException("Invalid AI settings file."); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
}

public sealed record AiSettingsInput(string Provider, string Model, string? ApiKey, string? LocalIp, int? LocalPort, string? EmbeddingModel = null);
public sealed record AiSettingsView(string? Provider, string? Model, bool HasApiKey, string? LocalIp, int? LocalPort, string? EmbeddingModel = null);
// Internal use only. Never serialize this record in an API response or logs.
public sealed record AiConnectionSettings(string Provider, string Model, string? ApiKey, string? LocalAddress, string? EmbeddingModel = null);
