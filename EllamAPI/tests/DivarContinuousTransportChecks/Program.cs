using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using EllamAPI.BackgroundJobs;

if (args.Length != 0 && args[0] == "child")
{
    while (await Console.In.ReadLineAsync() is { } line)
    {
        using var request = JsonDocument.Parse(line);
        var url = request.RootElement.GetProperty("url").GetString();
        if (url == "hang") { await Task.Delay(TimeSpan.FromMinutes(5)); continue; }
        if (url == "malformed") { Console.WriteLine("not json"); continue; }
        if (url == "oversized") { Console.WriteLine(new string('x', 512 * 1024 + 1)); continue; }
        Console.WriteLine(JsonSerializer.Serialize(new { status = "ok", value = url }));
    }
    return;
}

static DivarContinuousConnection NewConnection()
{
    var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true,
        RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    psi.ArgumentList.Add("child");
    var process = Process.Start(psi) ?? throw new Exception("child start failed");
    return (DivarContinuousConnection)(Activator.CreateInstance(typeof(DivarContinuousConnection),
        BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { process }, null)
        ?? throw new Exception("constructor missing"));
}
static void Assert(bool condition) { if (!condition) throw new Exception("transport assertion failed"); }
static async Task ExpectFailure<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

var connection = NewConnection();
var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(async n =>
{
    using var result = await connection.ExecuteAsync("listing", n.ToString(), false, default);
    return result.RootElement.GetProperty("value").GetString() == n.ToString();
}));
Assert(responses.All(x => x));
await connection.DisposeAsync();
await connection.DisposeAsync();
await ExpectFailure<InvalidOperationException>(async () => { using var result = await connection.ExecuteAsync("listing", "a", false, default); });

foreach (var value in new[] { "malformed", "oversized" })
{
    connection = NewConnection();
    if (value == "malformed")
        await ExpectFailure<JsonException>(async () => { using var result = await connection.ExecuteAsync("listing", value, false, default); });
    else
        await ExpectFailure<InvalidDataException>(async () => { using var result = await connection.ExecuteAsync("listing", value, false, default); });
    await ExpectFailure<InvalidOperationException>(async () => { using var result = await connection.ExecuteAsync("listing", "a", false, default); });
    await connection.DisposeAsync();
}
connection = NewConnection();
using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
    await ExpectFailure<OperationCanceledException>(async () => { using var result = await connection.ExecuteAsync("listing", "hang", false, cancel.Token); });
await connection.DisposeAsync();
Console.WriteLine("Continuous transport offline checks passed.");

