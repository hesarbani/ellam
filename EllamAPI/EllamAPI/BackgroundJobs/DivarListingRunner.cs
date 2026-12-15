using System.Diagnostics;
using System.Text;
using Application;

namespace EllamAPI.BackgroundJobs;

// One process observes one bounded listing. This does not reserve a domain
// quota, own a job lease, enqueue pages, or certify full page coverage.
public interface IDivarListingRunner
{
    Task<(DivarListingObservation? Observation, string? Error)> Observe(Guid sourceId, string url, CancellationToken ct);
}

public sealed class DivarListingRunner(IConfiguration config, IWebHostEnvironment environment) : IDivarListingRunner
{
    public async Task<(DivarListingObservation? Observation, string? Error)> Observe(Guid sourceId, string url, CancellationToken ct)
    {
        var directory = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "agents"));
        var browserPython = Path.Combine(directory, ".venv-browser", "Scripts", "python.exe");
        var executable = config["Agent:BrowserPythonExecutable"] ?? (File.Exists(browserPython) ? browserPython : config["Agent:PythonExecutable"] ?? "py");
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        info.Environment["PLAYWRIGHT_BROWSERS_PATH"] = config["Agent:BrowserBinariesPath"] ?? Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH") ?? Path.Combine(directory, ".playwright-browsers");
        if (Path.GetFileNameWithoutExtension(executable).Equals("py", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add("-3");
        foreach (var argument in new[] { "-m", "ellam_agents.divar_listing_browser", "--source-id", sourceId.ToString("D"), "--origin", "https://divar.ir", "--url", url })
            info.ArgumentList.Add(argument);
        Process? process = null;
        try
        {
            process = Process.Start(info);
            if (process is null) return (null, "LISTING_PROCESS_ERROR");
            process.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var outputTask = ReadBounded(process.StandardOutput, 512 * 1024, timeout.Token);
            var errorTask = Drain(process.StandardError, timeout.Token);
            // Read concurrently: waiting for exit first can deadlock on pipes.
            var output = await outputTask;
            await process.WaitForExitAsync(timeout.Token);
            await errorTask;
            if (!DivarListingOutput.TryParse(output, out var observation, out var error)) return (null, error);
            return process.ExitCode == 0 ? (observation, null) : (null, "LISTING_PROCESS_ERROR");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "LISTING_TIMEOUT"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        { return (null, "LISTING_PROCESS_ERROR"); }
        finally
        {
            if (process is not null)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                process.Dispose();
            }
        }
    }

    private static async Task<string> ReadBounded(StreamReader reader, int limit, CancellationToken ct)
    {
        var builder = new StringBuilder(); var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            if (builder.Length + read > limit) throw new InvalidOperationException("Agent output exceeded limit.");
            builder.Append(buffer, 0, read);
        }
        return builder.ToString();
    }

    private static async Task Drain(StreamReader reader, CancellationToken ct)
    {
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), ct) != 0) { }
    }
}
