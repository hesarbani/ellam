using System.Security.Cryptography;
using System.Text;
using EllamAPI;

const string key = "test-only-FakeSecret-123";
var config = new ConfigurationBuilder().AddInMemoryCollection().Build().GetSection("Account");
config["AppSecret"] = config["WebhookSecret"] = key;
config["SenderId"] = "42";

Task<IReadOnlyList<Incoming>> Read(string type, string body, bool corrupt = false)
{
    var request = new DefaultHttpContext().Request;
    var bytes = Encoding.UTF8.GetBytes(body);
    request.Body = new MemoryStream(bytes);
    var secret = corrupt ? key + "X" : key;
    if (type is "Instagram" or "WhatsApp")
        request.Headers["X-Hub-Signature-256"] = "sha256=" +
            Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes));
    else
        request.Headers[type == "Telegram" ? "X-Telegram-Bot-Api-Secret-Token" : "X-Ellam-Secret"] = secret;
    return ChannelInbound.ReadAsync(type, config, request, CancellationToken.None);
}

static void Assert(bool ok, string detail)
{
    if (!ok) throw new Exception(detail);
}

static async Task Reject<T>(Task task) where T : Exception
{
    try { await task; }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

foreach (var provider in new[] { "Telegram", "Bale" })
{
    const string body = """{"update_id":4,"message":{"chat":{"id":-111},"text":"سلام"}}""";
    Assert((await Read(provider, body)).Single() == new Incoming("4","-111",provider,"سلام"), provider);
    await Reject<UnauthorizedAccessException>(Read(provider, body, true));
}
const string rubika = """{"update":{"type":"NewMessage","chat_id":"c","new_message":{"message_id":"9","text":"hello"}}}""";
Assert((await Read("Rubika", rubika)).Single() == new Incoming("c:9","c","Rubika","hello"), "Rubika");
const string ig = """
{"entry":[{"id":"42","messaging":[
  {"sender":{"id":"87"},"message":{"mid":"m.001","text":"سلام"}},
  {"sender":{"id":"87"},"message":{"is_echo":true,"text":"echo"}}],
  "changes":[{"field":"comments","value":{"from":{"id":"90"},"id":"456","text":"test"}}]},
  {"id":"43","messaging":[{"message":{"text":"other account"}}]}]}
""";
var instagram = await Read("Instagram", ig);
Assert(instagram.Count == 2 && instagram[0].Sender == "87" && instagram[1].Sender == "comment:456", "Instagram routing");
await Reject<UnauthorizedAccessException>(Read("Instagram", ig, true));
await Reject<FormatException>(Read("Instagram", ig.Replace("456", "4/5")));
const string wa = """
{"entry":[{"changes":[
  {"value":{"metadata":{"phone_number_id":"42"},"messages":[{"id":"w1","from":"33","text":{"body":"test"}}]}},
  {"value":{"metadata":{"phone_number_id":"43"},"messages":[{"text":{"body":"other"}}]}},
  {"value":{"metadata":{"phone_number_id":"42"},"statuses":[{}]}}
]}]}
""";
Assert((await Read("WhatsApp", wa)).Single() == new Incoming("w1","33","WhatsApp","test"), "WhatsApp routing");
await Reject<UnauthorizedAccessException>(Read("WhatsApp", wa, true));
foreach (var provider in new[] { "Sms", "Phone", "Email", "Eitaa", "Webhook" })
{
    const string body = """{"id":"abc","sender":"one","subject":"title","text":"test"}""";
    Assert((await Read(provider, body)).Single() == new Incoming("abc","one","title","test"), provider);
    await Reject<UnauthorizedAccessException>(Read(provider, body, true));
}
await Reject<FormatException>(Read("Webhook","{}"));
await Reject<FormatException>(Read("Webhook","{"));
await Reject<FormatException>(Read("Webhook",new string(' ',1024 * 1024 + 1) + "{}"));
config["WebhookSecret"] = null;
await Reject<UnauthorizedAccessException>(Read("Rubika", rubika));
Console.WriteLine("Channel inbound checks passed.");
