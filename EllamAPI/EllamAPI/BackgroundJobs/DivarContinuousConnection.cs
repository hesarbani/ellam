using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace EllamAPI.BackgroundJobs;

// One process owns one profile lock. The caller must fence and commit each
// operation under the existing SQL lease; this transport does not own jobs.
public interface IDivarContinuousTransport : IAsyncDisposable
{
    Task<JsonDocument> ExecuteAsync(string operation, string? url, bool revealContact, CancellationToken ct);
}

public sealed class DivarContinuousConnection : IDivarContinuousTransport
{
    private const int MaxResponse = 512 * 1024;
    private readonly Process process;
    private readonly SemaphoreSlim mutex = new(1, 1);
    private readonly Task stderrDrain;
    private readonly char[] readBuffer = new char[4096];
    private int readOffset;
    private int readCount;
    private bool closed;
    private bool disposed;

    private DivarContinuousConnection(Process process)
    {
        this.process = process;
        stderrDrain = DrainAsync(process.StandardError);
    }

    public static async Task<DivarContinuousConnection> StartAsync(IConfiguration config, IWebHostEnvironment environment, Guid sourceId, CancellationToken ct)
    {
        if (sourceId == Guid.Empty) throw new ArgumentException("Invalid source", nameof(sourceId));
        var directory = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "agents"));
        var venv = Path.Combine(directory, ".venv-browser", "Scripts", "python.exe");
        var executable = config["Agent:BrowserPythonExecutable"] ?? (File.Exists(venv) ? venv : config["Agent:PythonExecutable"] ?? "py");
        var info = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        info.Environment["PLAYWRIGHT_BROWSERS_PATH"] = config["Agent:BrowserBinariesPath"] ?? Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH") ?? Path.Combine(directory, ".playwright-browsers");
        if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add("-3");
        foreach (var arg in new[] { "-m", "ellam_agents.divar_continuous_worker", "--source-id", sourceId.ToString("D") }) info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new InvalidOperationException("Browser process could not start");
        var connection = new DivarContinuousConnection(process);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            using var ready = await connection.ReadMessageAsync(timeout.Token);
            if (!ready.RootElement.TryGetProperty("status", out var status) || status.GetString() != "ready")
                throw new BrowserPreviewFailure(BrowserSessions.SafeFailureCode(ready.RootElement) ?? "BROWSER_FETCH_FAILED");
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    public async Task<JsonDocument> ExecuteAsync(string operation, string? url, bool revealContact, CancellationToken ct)
    {
        if (operation is not ("listing" or "return" or "ad" or "preflight") || url is null || url.Length > 2048)
            throw new ArgumentException("Invalid browser command");
        await mutex.WaitAsync(ct);
        try
        {
            if (closed || process.HasExited) throw new InvalidOperationException("Browser process is not running");
            var command = operation == "ad" ? JsonSerializer.Serialize(new { op = operation, url, reveal_contact = revealContact }) : JsonSerializer.Serialize(new { op = operation, url });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(150));
            try
            {
                await process.StandardInput.WriteLineAsync(command.AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                return await ReadMessageAsync(timeout.Token);
            }
            catch { Stop(); throw; }
        }
        finally { mutex.Release(); }
    }

    private async Task<JsonDocument> ReadMessageAsync(CancellationToken ct)
    {
        var output = new StringBuilder();
        while (true)
        {
            if (readOffset == readCount)
            {
                readCount = await process.StandardOutput.ReadAsync(readBuffer.AsMemory(), ct);
                readOffset = 0;
                if (readCount == 0) throw new EndOfStreamException("Browser process closed its output");
            }
            var newline = Array.IndexOf(readBuffer, '\n', readOffset, readCount - readOffset);
            var end = newline < 0 ? readCount : newline;
            var length = end - readOffset;
            if (length > MaxResponse - output.Length) throw new InvalidDataException("Browser response exceeded limit");
            output.Append(readBuffer, readOffset, length);
            readOffset = newline < 0 ? readCount : newline + 1;
            if (newline >= 0) break;
        }
        var document = JsonDocument.Parse(output.ToString());
        if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
        document.Dispose();
        throw new InvalidDataException("Invalid browser response");
    }

    private static async Task DrainAsync(StreamReader stream)
    {
        var buffer = new char[4096];
        try { while (await stream.ReadAsync(buffer) != 0) { } }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private void Stop()
    {
        closed = true;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        await mutex.WaitAsync();
        try
        {
            if (disposed) return;
            disposed = true;
            Stop();
            // A descendant can inherit the stderr pipe or a kill can fail. Do
            // not let either keep a worker shutdown or a profile release stuck.
            try { await stderrDrain.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { }
            process.Dispose();
        }
        finally { mutex.Release(); }
    }
}
