using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EllamAPI;

// Provider credentials and destinations come only from the server's per-channel
// configuration. Never include remote bodies, auth headers or bot URLs in errors.
public sealed class ChannelTransport
{
    internal static readonly ChannelTransport Default = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(3)
    }) { MaxResponseContentBufferSize = 256 * 1024 });

    private readonly HttpClient http;
    public ChannelTransport(HttpClient http) => this.http = http;

    public static Task<string> TestAsync(string type, IConfigurationSection config, CancellationToken ct) =>
        Default.Execute(type, config, null, ct);

    public static Task<string> SendAsync(string type, IConfigurationSection config, string recipient, string subject, string text, CancellationToken ct,
        string? mediaType = null, string? mediaUrl = null, Guid? requestId = null)
    {
        if (string.IsNullOrWhiteSpace(recipient) || recipient.Any(char.IsControl) || string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Invalid destination or empty message.");
        return Default.Execute(type, config, new Outgoing(recipient.Trim(), subject, text, mediaType, mediaUrl, requestId), ct);
    }

    internal sealed record Outgoing(string To, string Subject, string Text, string? MediaType = null, string? MediaUrl = null, Guid? RequestId = null);
    private const string Verified = "اتصال به حساب سرویس‌دهنده بررسی شد.";

    private static string Required(IConfigurationSection config, string key) =>
        !string.IsNullOrWhiteSpace(config[key]) ? config[key]! : throw new InvalidOperationException($"Missing {key}");

    internal async Task<string> Execute(string type, IConfigurationSection config, Outgoing? message, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            if (type == "Webhook" || !string.IsNullOrWhiteSpace(config["BridgeUrl"]))
                return await Bridge(type, config, message, token);
            return type switch
            {
                "Telegram" or "Bale" or "Eitaa" or "Rubika" => await Bot(type, config, message, token),
                "Instagram" or "WhatsApp" => await Meta(type, config, message, token),
                "Email" => await Mail(config, message, token),
                "Sms" when !string.IsNullOrWhiteSpace(config["KavenegarKey"]) => await Kavenegar(config, message, token),
                "Phone" or "Sms" => await Twilio(type, config, message, token),
                _ => throw new InvalidOperationException("Unsupported provider.")
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            throw new InvalidOperationException(message is null
                ? "آزمون اتصال ناموفق بود. تنظیمات و دسترسی سرویس را بررسی کنید."
                : "پذیرش پیام تأیید نشد. پیش از تلاش مجدد وضعیت را نزد ارائه‌دهنده بررسی کنید.");
        }
    }

    private async Task<JsonElement> Request(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static string Receipt(JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) throw new InvalidDataException();
        var id = value.ToString();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.Any(char.IsControl)) throw new InvalidDataException();
        return id;
    }

    private async Task<string> Bot(string type, IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var token = Required(config, "Token");
        if (!Regex.IsMatch(token, @"\A[A-Za-z0-9:_-]+\z")) throw new InvalidDataException();
        var prefix = type switch
        {
            "Telegram" => "https://api.telegram.org/bot",
            "Bale" => "https://tapi.bale.ai/bot",
            "Eitaa" => "https://eitaayar.ir/api/",
            "Rubika" => "https://botapi.rubika.ir/v3/",
            _ => throw new InvalidOperationException()
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, prefix + token + (m is null ? "/getMe" : "/sendMessage"));
        var fields = new Dictionary<string, string>();
        if (m != null) { fields["chat_id"] = m.To; fields["text"] = m.Text; }
        req.Content = type == "Rubika" ? JsonContent.Create(fields) : new FormUrlEncodedContent(fields);
        var result = await Request(req, ct);
        if (type == "Rubika")
        {
            if (result.GetProperty("status").GetString() != "OK") throw new InvalidDataException();
            return m is null ? Verified : Receipt(result.GetProperty("data").GetProperty("message_id"));
        }
        if (!result.GetProperty("ok").GetBoolean()) throw new InvalidDataException();
        return m is null ? Verified : Receipt(result.GetProperty("result").GetProperty("message_id"));
    }

    private async Task<string> Meta(string type, IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var whatsapp = type == "WhatsApp";
        var host = whatsapp ? "graph.facebook.com" : "graph.instagram.com";
        var version = Required(config, "Version");
        var sender = Required(config, "SenderId");
        if (!Regex.IsMatch(version, @"\Av[0-9]+\.[0-9]+\z") || !sender.All(char.IsAsciiDigit))
            throw new InvalidDataException();
        var comment = !whatsapp && m != null && m.To.StartsWith("comment:", StringComparison.Ordinal);
        var target = comment ? m!.To["comment:".Length..] : sender;
        if (target.Length == 0 || !target.All(char.IsAsciiDigit)) throw new InvalidDataException();
        var url = $"https://{host}/{version}/{target}";
        using var req = new HttpRequestMessage(m is null ? HttpMethod.Get : HttpMethod.Post,
            url + (m is null ? "?fields=id" : comment ? "/replies" : "/messages"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required(config, "Token"));
        if (comment)
            req.Content = JsonContent.Create(new { message = m!.Text });
        else if (whatsapp && m?.MediaType is "document" or "image")
            req.Content = JsonContent.Create(new Dictionary<string,object> {
                ["messaging_product"] = "whatsapp", ["to"] = m.To.TrimStart('+'), ["type"] = m.MediaType,
                [m.MediaType] = new { link = m.MediaUrl, caption = m.Text }
            });
        else if (m != null)
            req.Content = whatsapp
                ? JsonContent.Create(new { messaging_product = "whatsapp", to = m.To.TrimStart('+'), type = "text", text = new { body = m.Text } })
                : JsonContent.Create(new { recipient = new { id = m.To }, message = new { text = m.Text } });
        var result = await Request(req, ct);
        if (m is null) return Receipt(result.GetProperty("id")) == sender ? Verified : throw new InvalidDataException();
        if (comment) return Receipt(result.GetProperty("id"));
        return Receipt(whatsapp ? result.GetProperty("messages")[0].GetProperty("id") : result.GetProperty("message_id"));
    }

    private async Task<string> Twilio(string type, IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var sid = Required(config, "AccountSid");
        var from = Required(config, "From");
        if (!Regex.IsMatch(sid, @"\AAC[0-9a-fA-F]{32}\z")) throw new InvalidDataException();
        var url = "https://api.twilio.com/2010-04-01/Accounts/" + sid;
        var phone = type == "Phone";
        using var req = new HttpRequestMessage(m is null ? HttpMethod.Get : HttpMethod.Post,
            url + (m is null ? ".json" : phone ? "/Calls.json" : "/Messages.json"));
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(sid + ":" + Required(config, "Token")));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        if (m != null)
        {
            var to = m.To.StartsWith('+') ? m.To : "+" + m.To;
            if (!Regex.IsMatch(to, @"\A\+[1-9][0-9]{6,14}\z")) throw new InvalidDataException();
            var fields = new Dictionary<string,string> { ["From"] = from, ["To"] = to };
            if (phone)
            {
                var say = new XElement("Say", m.Text);
                if (config["Language"] is { Length: > 0 } language) say.SetAttributeValue("language", language);
                fields["Twiml"] = new XElement("Response", say).ToString(SaveOptions.DisableFormatting);
            }
            else fields["Body"] = m.Text;
            req.Content = new FormUrlEncodedContent(fields);
        }
        var result = await Request(req, ct);
        var id = Receipt(result.GetProperty("sid"));
        if (m is null) return id == sid && result.GetProperty("status").GetString() == "active" ? Verified : throw new InvalidDataException();
        if (result.GetProperty("status").GetString() is "failed" or "undelivered" or "canceled") throw new InvalidDataException();
        return id;
    }

    private async Task<string> Kavenegar(IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var key = Required(config,"KavenegarKey");
        if (!Regex.IsMatch(key, @"\A[A-Za-z0-9_-]+\z")) throw new InvalidDataException();
        var path = m == null ? "account/info" : "sms/send";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.kavenegar.com/v1/{key}/{path}.json");
        if (m != null)
        {
            if (!Regex.IsMatch(m.To, @"\A\+?[0-9]{7,15}\z")) throw new InvalidDataException();
            request.Content = new FormUrlEncodedContent(new Dictionary<string,string> {
                ["sender"] = Required(config,"From"), ["receptor"] = m.To, ["message"] = m.Text
            });
        }
        var response = await Request(request,ct);
        if (response.GetProperty("return").GetProperty("status").GetInt32() != 200) throw new InvalidDataException();
        if (m == null) return Verified;
        var id = Receipt(response.GetProperty("entries")[0].GetProperty("messageid"));
        return id != "0" ? id : throw new InvalidDataException();
    }

    private async Task<string> Mail(IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var host = Required(config, "Host");
        var port = config.GetValue("Port", 587);
        var from = new MailAddress(Required(config, "From"));
        var credentials = new NetworkCredential(Required(config, "Username"), Required(config, "Password"));
        if (m is null)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            async Task Expect(string code)
            {
                for (var i = 0; i < 64; ++i)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line == null || !line.StartsWith(code, StringComparison.Ordinal)) throw new InvalidDataException();
                    if (line.Length < 4 || line[3] != '-') return;
                }
                throw new InvalidDataException();
            }
            await Expect("220");
            await stream.WriteAsync("EHLO ellam.local\r\n"u8.ToArray(), ct);
            await Expect("250");
            await stream.WriteAsync("STARTTLS\r\n"u8.ToArray(), ct);
            await Expect("220");
            using var tls = new SslStream(stream);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct);
            return "اتصال امن SMTP برقرار شد. نام کاربری و گذرواژه آزمایش نشد.";
        }
        using var smtp = new SmtpClient(host, port) { EnableSsl = true, Credentials = credentials };
        using var mail = new MailMessage(from, new MailAddress(m.To))
        {
            Subject = m.Subject, Body = m.Text, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8
        };
        var id = $"<{Guid.NewGuid():N}@{from.Host}>";
        mail.Headers.Add("Message-ID", id);
        await smtp.SendMailAsync(mail, ct);
        return id;
    }

    private async Task<string> Bridge(string type, IConfigurationSection config, Outgoing? m, CancellationToken ct)
    {
        var url = new Uri(Required(config, "BridgeUrl"), UriKind.Absolute);
        var secret = Required(config, "BridgeSecret");
        if (url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 || secret.Length < 32)
            throw new InvalidDataException();
        var body = JsonSerializer.Serialize(new
        {
            action = m is null ? "test" : "send", type, recipient = m?.To, subject = m?.Subject, text = m?.Text,
            requestId = m?.RequestId ?? Guid.NewGuid()
        });
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(time + "." + body));
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Ellam-Timestamp", time);
        req.Headers.Add("X-Ellam-Signature", Convert.ToHexStringLower(mac));
        var result = await Request(req, ct);
        if (!result.GetProperty("ok").GetBoolean()) throw new InvalidDataException();
        return m is null ? "اتصال به درگاه تأیید شد." : Receipt(result.GetProperty("id"));
    }
}
