using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

var sqlServer = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var database = "EllamSourceAiTest_" + Guid.NewGuid().ToString("N");
var settingsDir = Path.Combine(Path.GetTempPath(), database);
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={sqlServer};Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try
{
    await db.Database.MigrateAsync();
    var source = new DiscoverySource { Name = "Fixture", BaseUrl = "https://example.com/", Status = SourceReviewStatus.Approved };
    db.DiscoverySources.Add(source); await db.SaveChangesAsync();
    var settings = new AiSettingsStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiSettings:Directory"] = settingsDir }).Build());
    var preview = new FakePreview();
    var url = "https://example.com/business";
    try { await settings.SaveAsync(new AiSettingsInput("OpenAI", "fixture", "fixture-key", null, null), default); throw new Exception("Cloud model accepted"); } catch (ArgumentException) { }
    var noConsent = await SourcePageAiEndpoint.Handle(source.Id, new(url), db, preview, settings, default);
    if (noConsent is not IStatusCodeHttpResult { StatusCode: 409 } || preview.Calls != 0) throw new Exception("External consent must precede page fetch.");
    var outside = await SourcePageAiEndpoint.Handle(source.Id, new("https://other.example/"), db, preview, settings, default);
    if (outside is not IStatusCodeHttpResult { StatusCode: 409 } || preview.Calls != 0) throw new Exception("Out-of-scope page accepted.");
    using var socket = new TcpListener(IPAddress.Loopback, 0); socket.Start(); var port = ((IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
    using var server = new HttpListener(); server.Prefixes.Add($"http://127.0.0.1:{port}/"); server.Start();
    await settings.SaveAsync(new AiSettingsInput("Ollama", "fixture", null, "127.0.0.1", port), default);
    var responseTask = Task.Run(async () => {
        var context = await server.GetContextAsync();
        using var reader = new StreamReader(context.Request.InputStream); await reader.ReadToEndAsync();
        var response = JsonSerializer.Serialize(new { done = true, done_reason = "stop", message = new { content = JsonSerializer.Serialize(new { suggestions = new[] { new { key = "city", value = "تهران", evidence = "نشانی: تهران" } } }) } });
        var bytes = Encoding.UTF8.GetBytes(response); context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
    });
    var result = await SourcePageAiEndpoint.Handle(source.Id, new(url), db, preview, settings, default);
    await responseTask;
    if (result is not IStatusCodeHttpResult { StatusCode: 200 } || result is not IValueHttpResult value || !JsonSerializer.Serialize(value.Value, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Contains("تهران", StringComparison.Ordinal))
        throw new Exception("Valid local AI result rejected.");
    preview.OnFetch = async () => { await using var other = new EllamDbContext(options); var row = await other.DiscoverySources.SingleAsync(x => x.Id == source.Id); row.Revision++; await other.SaveChangesAsync(); };
    var changed = await SourcePageAiEndpoint.Handle(source.Id, new(url), db, preview, settings, default);
    if (changed is not IStatusCodeHttpResult { StatusCode: 409 }) throw new Exception("Changed source was accepted.");
    Console.WriteLine("SourcePageAiChecks passed: consent, host scope, fake local provider, revision fencing.");
}
finally
{
    await db.Database.EnsureDeletedAsync();
    if (Directory.Exists(settingsDir)) Directory.Delete(settingsDir, true);
}

sealed class FakePreview : IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct)
    {
        Calls++; if (OnFetch is not null) await OnFetch();
        return new(new PreviewObservation(url, "نشانی: تهران", [], null, "unknown", "requires_policy_check"), DateTimeOffset.UtcNow);
    }
    public int Calls { get; private set; }
    public Func<Task>? OnFetch { get; set; }
    public Task<PreviewObservation> Fetch(string url, string host, CancellationToken ct) => throw new NotSupportedException();
    public async Task<AiPreviewObservation> FetchForAi(string url, string host, CancellationToken ct)
    {
        Calls++; if (OnFetch is not null) await OnFetch();
        return new(new PreviewObservation(url, "Fixture", [], null, "unknown", "requires_policy_check"), "نشانی: تهران");
    }
}
