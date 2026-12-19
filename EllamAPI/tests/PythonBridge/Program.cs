using Infrastrcuture;

if (args.Length != 1 || !File.Exists(args[0])) throw new ArgumentException("Pass the full path to the Python executable.");
var directory = Path.Combine(Path.GetTempPath(), "ellam-bridge-test-" + Guid.NewGuid().ToString("N"));
var module = Path.Combine(directory, "ellam_agents");
var script = Path.Combine(module, "__main__.py");
Directory.CreateDirectory(module);
try
{
    await File.WriteAllTextAsync(script, "import json,sys\np=json.load(sys.stdin)\nprint(json.dumps({'source_url':p['source_url'],'title':'فروشگاه نمونه','phones':['02112345678'],'category':None,'contact_permission':'unknown','storage_permission':'requires_policy_check'},ensure_ascii=False))\n");
    var successScript = await File.ReadAllTextAsync(script);
    var bridge = new PythonDiscoveryPreview(args[0], directory);
    await File.WriteAllTextAsync(script, "import json,sys\njson.load(sys.stdin)\njson.dump({'error':'Source did not return a usable page (429)','retry_seconds':713},sys.stderr)\nsys.exit(1)\n");
    int? cooldown = null;
    var limitedBridge = new PythonDiscoveryPreview(args[0], directory, (host, seconds, ct) =>
    {
        if (host != "example.com") throw new Exception("Invalid host");
        cooldown = seconds;
        return Task.CompletedTask;
    });
    foreach (var sitemap in new[] { false, true })
    {
        try
        {
            if (sitemap) await limitedBridge.FetchSitemapBatch("https://example.com/a", "example.com", 0, null, 2, 1024, CancellationToken.None);
            else await limitedBridge.Fetch("https://example.com/a", "example.com", CancellationToken.None);
            throw new Exception("Expected throttling");
        }
        catch (Application.DiscoveryPreviewException ex) when (ex.HttpStatus == 429 && cooldown == 713) { }
    }
    await File.WriteAllTextAsync(script, successScript);
    var result = await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None);
    if (result.SourceUrl != "https://example.com/ad" || result.Title != "فروشگاه نمونه" || result.Phones.Length != 1 || result.ContactPermission != "unknown") throw new InvalidOperationException("Python bridge response did not match the contract.");
    await File.WriteAllTextAsync(script, "import json,sys\np=json.load(sys.stdin)\nr={'source_url':p['source_url'],'title':'test','phones':[],'contact_permission':'unknown','storage_permission':'requires_policy_check'}\nif p.get('include_ai_content') is True: r['ai_content']='آدرس آزمایشی'\nprint(json.dumps(r,ensure_ascii=False))\n");
    var aiResult = await bridge.FetchForAi("https://example.com/ad", "example.com", CancellationToken.None);
    if (aiResult.Content != "آدرس آزمایشی") throw new InvalidOperationException("Opt-in AI content was not passed through the bridge.");
    await File.WriteAllTextAsync(script, "import json,sys\np=json.load(sys.stdin)\nr={'source_url':p['source_url'],'title':'test','phones':[],'contact_permission':'unknown','storage_permission':'requires_policy_check'}\nif p.get('include_structure_sample') is True: r.update(structure_sample='<main>',jsonld_structure_sample='{\\\"name\\\":\\\"[redacted]\\\"}')\nprint(json.dumps(r))\n");
    var structure = await bridge.FetchForStructure("https://example.com/ad", "example.com", CancellationToken.None);
    if (structure.HtmlSample != "<main>" || !structure.JsonLdSample.Contains("name", StringComparison.Ordinal)) throw new InvalidOperationException("Structure evidence did not pass through the bridge.");
    await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None);
    await File.WriteAllTextAsync(script, "import sys,json\nprint(json.dumps({'error':'Source did not return a usable page (403)'}),file=sys.stderr)\nsys.exit(1)\n");
    var meaningfulError = false;
    try { await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None); }
    catch (Application.DiscoveryPreviewException ex) when (ex.Message.Contains("403")) { meaningfulError = true; }
    if (!meaningfulError) throw new InvalidOperationException("Source error status was not safely reported.");
    await File.WriteAllTextAsync(script, "print('not json')\n");
    var invalidRejected = false;
    try { await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None); }
    catch (InvalidOperationException) { invalidRejected = true; }
    if (!invalidRejected) throw new InvalidOperationException("Invalid Python output was not rejected.");
    await File.WriteAllTextAsync(script, "print('{\"source_url\":\"https://example.com/ad\",\"title\":\"test\",\"phones\":[],\"contact_permission\":\"approved\",\"storage_permission\":\"requires_policy_check\"}')\n");
    invalidRejected = false;
    try { await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None); }
    catch (InvalidOperationException) { invalidRejected = true; }
    if (!invalidRejected) throw new InvalidOperationException("A fabricated contact permission was accepted.");
    foreach (var stream in new[] { "stdout", "stderr" })
    {
        await File.WriteAllTextAsync(script, $"import sys\nsys.{stream}.write('x' * (1024 * 1024))\nsys.{stream}.flush()\n");
        var limited = false;
        try { await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("اندازه مجاز")) { limited = true; }
        if (!limited) throw new InvalidOperationException($"Excessive Python {stream} was not rejected.");
    }
    await File.WriteAllTextAsync(script, "import json,sys\np=json.load(sys.stdin)\nprint(json.dumps({'source_url':p['source_url'],'title':'test','phones':[],'contact_permission':'unknown','storage_permission':'requires_policy_check'}))\n");
    await bridge.Fetch("https://example.com/ad", "example.com", CancellationToken.None);
    var marker = Path.Combine(directory, "started");
    await File.WriteAllTextAsync(script, "import json,sys,time,pathlib\np=json.load(sys.stdin)\npathlib.Path('started').write_text('1')\ntime.sleep(1)\nprint(json.dumps({'source_url':p['source_url'],'title':'test','phones':[],'contact_permission':'unknown','storage_permission':'requires_policy_check'}))\n");
    var first = bridge.Fetch("https://example.com/first", "example.com", CancellationToken.None);
    var deadline = DateTime.UtcNow.AddSeconds(10);
    while (!File.Exists(marker) && DateTime.UtcNow < deadline) await Task.Delay(20);
    if (!File.Exists(marker)) throw new InvalidOperationException("First process did not start.");
    var second = bridge.Fetch("https://example.com/second", "example.com", CancellationToken.None);
    using (var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
    {
        try { await bridge.Fetch("https://example.com/cancelled", "example.com", cancelled.Token); throw new InvalidOperationException("Queued cancellation was ignored."); }
        catch (OperationCanceledException) { }
    }
    await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
    if (second.Result.SourceUrl != "https://example.com/second") throw new InvalidOperationException("Queued fetch did not run after first fetch.");
    File.Delete(marker);
    Console.WriteLine("Python bridge passed: UTF-8, JSON contract, output limits and recovery after rejection.");
}
finally
{
    var markerPath = Path.Combine(directory, "started");
    if (File.Exists(markerPath)) File.Delete(markerPath);
    if (File.Exists(script)) File.Delete(script);
    if (Directory.Exists(module)) Directory.Delete(module);
    if (Directory.Exists(directory)) Directory.Delete(directory);
}
