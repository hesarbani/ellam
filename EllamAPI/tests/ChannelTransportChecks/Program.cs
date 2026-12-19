using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EllamAPI;

var config = new ConfigurationManager().GetSection("provider");
config["Token"] = "mock-token";
config["Version"] = "v26.0";
config["SenderId"] = "123";
config["AccountSid"] = "AC" + new string('a',32);
config["From"] = "+12025550100";
var message = new ChannelTransport.Outgoing("+12025550101", "title", "hello <test>");
var handler = new Mock();
using var http = new HttpClient(handler);
var transport = new ChannelTransport(http);
Task<string> Run(string type, ChannelTransport.Outgoing? input) => transport.Execute(type, config, input, default);
void Require(bool condition) { if (!condition) throw new Exception($"Mock request {handler.Count} failed"); }

foreach (string type in new[] { "Telegram", "Bale", "Eitaa", "Rubika" })
{
    handler.Reply = type == "Rubika" ? """{"status":"OK","data":{"message_id":"42"}}""" : """{"ok":true,"result":{"message_id":42}}""";
    await Run(type,null);
    Require(handler.Path.EndsWith("/getMe") && !handler.Body.Contains("hello"));
    Require(await Run(type,message) == "42" && handler.Path.EndsWith("/sendMessage") && handler.Body.Contains("chat_id"));
}
handler.Reply = """{"messages":[{"id":"wa-id"}]}""";
Require(await Run("WhatsApp",message) == "wa-id" && handler.Path == "/v26.0/123/messages");
foreach (var media in new[] {"image","document"})
{
    Require(await Run("WhatsApp", message with { MediaType=media, MediaUrl="https://example.invalid/item" }) == "wa-id");
    Require(JsonDocument.Parse(handler.Body).RootElement.GetProperty(media).GetProperty("link").GetString() == "https://example.invalid/item");
}
handler.Reply = """{"message_id":"dm-id"}""";
Require(await Run("Instagram",message) == "dm-id" && handler.Path.EndsWith("/messages"));
handler.Reply = """{"id":"review"}""";
Require(await Run("Instagram",message with {To="comment:999"}) == "review" && handler.Path == "/v26.0/999/replies");
int before = handler.Count;
try { await Run("Instagram",message with {To="comment:../messages"}); throw new Exception(); }
catch (InvalidOperationException) { Require(handler.Count == before); }
handler.Reply = """{"sid":"receipt","status":"queued"}""";
Require(await Run("Sms",message) == "receipt" && handler.Path.EndsWith("/Messages.json") && handler.Body.Contains("Body="));
Require(await Run("Phone",message) == "receipt" && handler.Path.EndsWith("/Calls.json") && Uri.UnescapeDataString(handler.Body).Contains("&lt;test&gt;"));
config["KavenegarKey"] = "mock";
handler.Reply = """{"return":{"status":200},"entries":[{"messageid":654}]}""";
Require(await Run("Sms",null) != "" && handler.Path.EndsWith("/account/info.json"));
Require(await Run("Sms",message) == "654" && handler.Path.EndsWith("/sms/send.json") && handler.Body.Contains("receptor="));
config["BridgeUrl"] = "https://example.invalid/notify";
config["BridgeSecret"] = new string('b',32);
handler.Reply = """{"ok":true,"id":"mock"}""";
await Run("Webhook",null);
Require(JsonDocument.Parse(handler.Body).RootElement.GetProperty("action").GetString() == "test");
Require(await Run("Webhook",message) == "mock");
var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(config["BridgeSecret"]!),Encoding.UTF8.GetBytes(handler.Timestamp + "." + handler.Body));
Require(handler.Signature == Convert.ToHexStringLower(signature));
var requestId = Guid.NewGuid();
Require(await Run("Sms",message with { RequestId = requestId }) == "mock");
Require(JsonDocument.Parse(handler.Body).RootElement.GetProperty("requestId").GetGuid() == requestId);
foreach (var bad in new[] { """{"ok":false}""", """{"ok":true}""", "mock-token" })
{
    handler.Reply = bad;
    try { await Run("Webhook",message); throw new Exception("Invalid receipt accepted"); }
    catch (InvalidOperationException e) { Require(!e.ToString().Contains("mock-token")); }
}
Console.WriteLine($"Passed {handler.Count} offline provider requests");

sealed class Mock : HttpMessageHandler
{
    public string Body = "", Path = "", Signature = "", Timestamp = "", Reply = "";
    public int Count;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Count++;
        Body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
        Path = req.RequestUri!.AbsolutePath;
        if (req.Headers.Contains("X-Ellam-Signature"))
        {
            Signature = req.Headers.GetValues("X-Ellam-Signature").Single();
            Timestamp = req.Headers.GetValues("X-Ellam-Timestamp").Single();
        }
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
    }
}
