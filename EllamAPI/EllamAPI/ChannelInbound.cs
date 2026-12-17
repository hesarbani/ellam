using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EllamAPI;

public record Incoming(string Id, string Sender, string Subject, string Text);

public static class ChannelInbound
{
    private const int BodyLimit = 1024 * 1024;

    public static async Task<IReadOnlyList<Incoming>> ReadAsync(
        string type, IConfigurationSection config, HttpRequest request, CancellationToken ct)
    {
        var meta = type is "Instagram" or "WhatsApp";
        var secret = config[meta ? "AppSecret" : "WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 16) throw new UnauthorizedAccessException();
        if (!meta)
        {
            var header = type == "Telegram" ? "X-Telegram-Bot-Api-Secret-Token" : "X-Ellam-Secret";
            Check(request, header, secret);
        }
        if (request.ContentLength > BodyLimit) throw new FormatException();
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > BodyLimit) throw new FormatException();
            buffer.Write(chunk, 0, read);
        }
        var raw = buffer.ToArray();
        if (meta)
        {
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), raw);
            Check(request, "X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(mac));
            if (string.IsNullOrWhiteSpace(config["SenderId"])) throw new UnauthorizedAccessException();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return Parse(type, config["SenderId"], doc.RootElement);
        }
        catch (JsonException ex) { throw new FormatException("Invalid webhook JSON", ex); }
    }

    private static void Check(HttpRequest request, string header, string expected)
    {
        var values = request.Headers[header];
        if (values.Count != 1 || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(values[0] ?? "")))
            throw new UnauthorizedAccessException();
    }

    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    private static string? Value(JsonElement obj, string key)
    {
        var field = Field(obj, key);
        return field.ValueKind switch
        {
            JsonValueKind.String => field.GetString(),
            JsonValueKind.Number => field.GetRawText(),
            _ => null
        };
    }

    private static IEnumerable<JsonElement> Items(JsonElement obj, string key)
    {
        var field = Field(obj, key);
        if (field.ValueKind == JsonValueKind.Undefined) yield break;
        if (field.ValueKind != JsonValueKind.Array) throw new FormatException();
        foreach (var item in field.EnumerateArray()) yield return item;
    }

    private static IReadOnlyList<Incoming> Parse(string type, string? account, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var result = new List<Incoming>();
        void Add(string? id, string? sender, string? text, string? subject = null)
        {
            if (string.IsNullOrWhiteSpace(subject)) subject = type;
            if (result.Count >= 100 || string.IsNullOrWhiteSpace(id) || id.Length > 254 ||
                string.IsNullOrWhiteSpace(sender) || sender.Length > 254 ||
                string.IsNullOrWhiteSpace(text) || text.Length > 10000 || subject.Length > 200)
                throw new FormatException();
            result.Add(new Incoming(id, sender.Trim(), subject.Trim(), text.Trim()));
        }

        switch (type)
        {
            case "Telegram":
            case "Bale":
            {
                var message = Field(root, "message");
                if (Field(Field(message, "from"), "is_bot").ValueKind == JsonValueKind.True) break;
                var text = Value(message, "text") ?? Value(message, "caption");
                if (text != null) Add(Value(root, "update_id"), Value(Field(message, "chat"), "id"), text);
                break;
            }
            case "Rubika":
            {
                var update = Field(root, "update");
                var message = Field(update, "new_message");
                if (Value(update, "type") != "NewMessage" || Value(message, "sender_type") == "Bot") break;
                if (Value(message, "text") is not { } text) break;
                var sender = Value(update, "chat_id");
                var id = Value(message, "message_id") ?? throw new FormatException();
                Add($"{sender}:{id}", sender, text);
                break;
            }
            case "WhatsApp":
                foreach (var entry in Items(root, "entry"))
                foreach (var change in Items(entry, "changes"))
                {
                    var value = Field(change, "value");
                    if (Value(Field(value, "metadata"), "phone_number_id") != account) continue;
                    foreach (var message in Items(value, "messages"))
                    {
                        var interactive = Field(message, "interactive");
                        var text = Value(Field(message, "text"), "body")
                            ?? Value(Field(message, "button"), "text")
                            ?? Value(Field(interactive, "button_reply"), "title")
                            ?? Value(Field(interactive, "list_reply"), "title")
                            ?? Value(Field(message, "image"), "caption")
                            ?? Value(Field(message, "video"), "caption")
                            ?? Value(Field(message, "document"), "caption");
                        if (text != null) Add(Value(message, "id"), Value(message, "from"), text);
                    }
                }
                break;
            case "Instagram":
                foreach (var entry in Items(root, "entry"))
                {
                    if (Value(entry, "id") != account) continue;
                    foreach (var item in Items(entry, "messaging"))
                    {
                        var message = Field(item, "message");
                        var sender = Value(Field(item, "sender"), "id");
                        if (sender == account || Field(message, "is_echo").ValueKind == JsonValueKind.True) continue;
                        if (Value(message, "text") is { } text) Add(Value(message, "mid"), sender, text);
                    }
                    foreach (var change in Items(entry, "changes"))
                    {
                        if (Value(change, "field") != "comments") continue;
                        var comment = Field(change, "value");
                        var sender = Value(Field(comment, "from"), "id");
                        if (sender == account || Value(comment, "text") is not { } text) continue;
                        var commentId = Value(comment, "id");
                        if (string.IsNullOrEmpty(commentId) || !commentId.All(char.IsAsciiDigit))
                            throw new FormatException();
                        Add(commentId, "comment:" + commentId, text, "نظر اینستاگرام (پاسخ عمومی)");
                    }
                }
                break;
            case "Sms":
            case "Phone":
            case "Email":
            case "Eitaa":
            case "Webhook":
                Add(Value(root, "id"), Value(root, "sender"), Value(root, "text"), Value(root, "subject"));
                break;
            default:
                throw new FormatException();
        }
        return result;
    }
}
