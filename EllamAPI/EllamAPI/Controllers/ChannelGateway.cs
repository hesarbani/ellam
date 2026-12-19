using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Domain;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static partial class ChannelGateway
{
    public sealed record VisitorMessage(string? Name, string? Content, Guid ClientRequestId);
    public sealed record Reply(string? Content, Guid? ClientRequestId, string? MediaType = null, string? MediaUrl = null);
    static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Iran Standard Time");
    static DateTimeOffset Midnight => new(TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Tehran).Date, Tehran));
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static IConfigurationSection Account(IConfiguration config, Guid id) => config.GetSection($"Communications:Accounts:{id}");
    static string? VisitorKey(HttpRequest request)
    {
        var key = request.Headers["X-Ellam-Visitor"].ToString();
        return key.Length == 64 && key.All(Uri.IsHexDigit) ? Hash(key) : null;
    }
    static bool Local(string type) => type is "WebForm" or "LiveChat" or "Manual";
    static string[] Keys(CommunicationChannel row, IConfigurationSection config)
    {
        if (Local(row.Type)) return [];
        var keys = new List<string>();
        if (row.Direction != "Outbound")
            keys.AddRange(row.Type is "WhatsApp" or "Instagram"
                ? new[] { "AppSecret", "SenderId", "VerifyToken" } : new[] { "WebhookSecret" });
        if (row.Direction != "Inbound")
        {
            string[] outgoing = config["BridgeUrl"] != null ? ["BridgeUrl", "BridgeSecret"] : row.Type switch {
                "WhatsApp" or "Instagram" => ["SenderId", "Token", "Version"],
                "Telegram" or "Bale" or "Rubika" => ["Token"],
                "Eitaa" => ["Token"],
                "Sms" when !string.IsNullOrWhiteSpace(config["KavenegarKey"]) => ["KavenegarKey", "From"],
                "Sms" or "Phone" => ["AccountSid", "Token", "From"],
                "Email" => ["Host", "Port", "Username", "Password", "From"],
                _ => ["BridgeUrl", "BridgeSecret"]
            };
            keys.AddRange(outgoing);
        }
        return keys.Distinct().ToArray();
    }
    static bool Configured(CommunicationChannel row, IConfigurationSection config) =>
        Keys(row, config).All(k => !string.IsNullOrWhiteSpace(config[k]) &&
            (k switch { "WebhookSecret" or "AppSecret" or "VerifyToken" => config[k]!.Length >= 16,
                "BridgeSecret" => config[k]!.Length >= 32, _ => true }));

    public static bool Apply(CommunicationChannel row, ChannelInput input, IConfiguration config)
    {
        if (input.DailyLimit is < 1 or > 10000 || input.IntervalSeconds is < 0 or > 86400 ||
            input.AssignedTo?.Length > 120 || row.Type == "WebForm" && row.Direction != "Inbound" ||
            row.Type == "LiveChat" && row.Direction != "Both") return false;
        if (!string.IsNullOrWhiteSpace(input.WorkStart) || !string.IsNullOrWhiteSpace(input.WorkEnd))
        {
            if (!TimeOnly.TryParseExact(input.WorkStart,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)
                || !TimeOnly.TryParseExact(input.WorkEnd,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var end) || start == end) return false;
            row.WorkStart = input.WorkStart;
            row.WorkEnd = input.WorkEnd;
        }
        else row.WorkStart = row.WorkEnd = null;
        row.AssignedTo = input.AssignedTo?.Trim();
        row.DailyLimit = input.DailyLimit;
        row.IntervalSeconds = input.IntervalSeconds;
        row.Status = input.Status!;
        return row.Status != "Active" || Configured(row, Account(config, row.Id));
    }

    public static async Task<IResult> List(EllamDbContext db, IConfiguration config, CancellationToken ct)
    {
        var today = Midnight;
        var rows = await db.CommunicationChannels.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var counts = await db.CommunicationMessages.AsNoTracking()
            .Where(x => x.ChannelId.HasValue && x.CreatedAt >= today)
            .GroupBy(x => x.ChannelId!.Value)
            .Select(g => new { Id = g.Key, Inbound = g.Count(m => m.Direction == "Inbound"),
                Outbound = g.Count(m => m.Direction == "Outbound" && m.ExternalId != null && !m.ExternalId.StartsWith("sms:") && !m.ExternalId.StartsWith("campaign:")) })
            .ToDictionaryAsync(x => x.Id, ct);
        return Results.Ok(rows.Select(c => {
            var account = Account(config, c.Id);
            var count = counts.GetValueOrDefault(c.Id);
            return new { c.Id, c.Name, c.Type, c.Status, c.Direction, c.Notes, c.Revision, c.CreatedAt, c.UpdatedAt,
                c.DailyLimit, c.IntervalSeconds, c.WorkStart, c.WorkEnd, c.AssignedTo, c.LastError,
                configured = Configured(c, account), setupKeys = Keys(c, account),
                deliveryHook = c.Type == "Sms" && !string.IsNullOrWhiteSpace(account["BridgeUrl"]) && account["DeliverySecret"] is {Length: >= 32},
                inboundToday = count?.Inbound ?? 0, outboundToday = count?.Outbound ?? 0 };
        }));
    }

    public static void MapGateways(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/communications");
        group.MapPost("/channels/{id:guid}/send", Send).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPost("/channels/{id:guid}/sms/prepare", PrepareSms).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPost("/channels/{id:guid}/sms/{requestId:guid}/stop", StopSms).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapPost("/channels/{id:guid}/test", Test).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        group.MapPost("/messages/{id:guid}/reply", SendReply).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        group.MapGet("/hooks/{id:guid}", Verify).RequireRateLimiting("visitor");
        group.MapPost("/hooks/{id:guid}", Receive).RequireRateLimiting("channel-hook");
        group.MapPost("/hooks/{id:guid}/delivery", Delivery).RequireRateLimiting("channel-hook");
        var site = group.MapGroup("/public/{id:guid}").RequireRateLimiting("visitor");
        site.MapGet("/", ReadChat);
        site.MapPost("/", Submit);
    }

    static async Task<IResult> Test(Guid id, EllamDbContext db, IConfiguration config, ClaimsPrincipal user, CancellationToken ct)
    {
        var channel = await db.CommunicationChannels.FindAsync([id],ct);
        if (channel is null) return Results.NotFound();
        var account = Account(config,id);
        string message;
        try
        {
            if (!Configured(channel,account)) throw new InvalidOperationException();
            message = Local(channel.Type) ? "کانال داخلی آماده است." :
                channel.Direction == "Inbound" ? "تنظیمات دریافت موجود است. برای تأیید مسیر، رویداد آزمایشی ارائه‌دهنده لازم است." :
                await ChannelTransport.TestAsync(channel.Type, account, ct);
            channel.LastError = null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            message = channel.LastError = "آزمون ناموفق بود. تنظیمات حساب، مجوز و دسترسی شبکه را بررسی کنید.";
        }
        db.CommunicationChannelEvents.Add(new() { ChannelId = id, ActorId = user.FindFirstValue(ClaimTypes.NameIdentifier)!,
            Action = channel.LastError == null ? "TestPassed" : "TestFailed" });
        await db.SaveChangesAsync(ct);
        return channel.LastError == null ? Results.Ok(new { message }) : Results.BadRequest(new { error = message });
    }

    static async Task<IResult> Verify(Guid id, HttpRequest request, IConfiguration config, EllamDbContext db, CancellationToken ct)
    {
        var key = Account(config,id)["VerifyToken"];
        var q = request.Query;
        if (key is not { Length: >= 16 } || q["hub.mode"] != "subscribe" ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(q["hub.verify_token"].ToString()))
            || !await db.CommunicationChannels.AnyAsync(c => c.Id == id && (c.Type == "WhatsApp" || c.Type == "Instagram") && c.Direction != "Outbound" && c.Status != "Disabled",ct))
            return Results.Unauthorized();
        return Results.Text(q["hub.challenge"].ToString(), "text/plain");
    }


    static async Task<IResult> Receive(Guid id, HttpRequest request, IConfiguration config, EllamDbContext db, CancellationToken ct)
    {
        var row = await db.CommunicationChannels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.Status == "Active" && c.Direction != "Outbound",ct);
        if (row == null || Local(row.Type)) return Results.NotFound();
        IReadOnlyList<Incoming> batch;
        try { batch = await ChannelInbound.ReadAsync(row.Type,Account(config,id),request,ct); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or JsonException or KeyNotFoundException)
        { return Results.BadRequest(); }
        var messages = batch.Select(m => new CommunicationMessage {
            ChannelId = id, ExternalId = "hook:" + Hash(m.Id), ThreadKey = Hash(m.Sender),
            Sender = m.Sender, Subject = m.Subject, Content = m.Text, CreatedBy = "gateway"
        });
        return await Store(db, messages, ct);
    }

    static async Task<IResult> Store(EllamDbContext db, IEnumerable<CommunicationMessage> messages, CancellationToken ct)
    {
        var added = 0;
        foreach (var m in messages.DistinctBy(m => m.ExternalId))
        {
            if (await db.CommunicationMessages.AnyAsync(x => x.ChannelId == m.ChannelId && x.ExternalId == m.ExternalId,ct)) continue;
            db.CommunicationMessages.Add(m);
            try { await db.SaveChangesAsync(ct); added++; }
            catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
            { db.Entry(m).State = EntityState.Detached; }
        }
        return Results.Ok(new { added });
    }

    static Task<CommunicationChannel?> Site(EllamDbContext db, Guid id, CancellationToken ct) =>
        db.CommunicationChannels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.Status == "Active"
            && c.Direction != "Outbound" && (c.Type == "LiveChat" || c.Type == "WebForm"), ct);

    static async Task<IResult> ReadChat(Guid id, HttpRequest request, EllamDbContext db, CancellationToken ct)
    {
        var channel = await Site(db,id,ct);
        if (channel is null) return Results.NotFound();
        var key = VisitorKey(request);
        if (key == null) return Results.BadRequest();
        var items = await db.CommunicationMessages.AsNoTracking()
            .Where(m => channel.Type == "LiveChat" && m.ChannelId == id && m.ThreadKey == key &&
                (m.Direction == "Inbound" || m.Status == "Sent"))
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(100)
            .Select(m => new { m.Id, m.Content, m.Direction, m.CreatedAt }).ToListAsync(ct);
        items.Reverse();
        return Results.Ok(new { channel.Name, channel.Type, items });
    }

    static async Task<IResult> Submit(Guid id, VisitorMessage input, HttpRequest request, EllamDbContext db, CancellationToken ct)
    {
        var channel = await Site(db,id,ct);
        if (channel is null) return Results.NotFound();
        var key = VisitorKey(request);
        if (key == null || input.ClientRequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.Name) ||
            input.Name.Length > 120 || input.Name.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(input.Content) || input.Content.Length > 4000) return Results.BadRequest();
        var m = new CommunicationMessage { ChannelId = id, ThreadKey = key,
            ExternalId = $"site:{key}:{input.ClientRequestId:N}", Sender = input.Name.Trim(),
            Subject = channel.Type == "LiveChat" ? "گفتگوی سایت" : "درخواست از فرم سایت",
            Content = input.Content.Trim(), CreatedBy = "visitor" };
        return await Store(db,[m],ct);
    }

    public sealed record Outgoing(string? Recipient,string? Subject,string? Content,Guid ClientRequestId,
        string? MediaType = null, string? MediaUrl = null, Guid? ContactId = null, string? Purpose = null);

    static async Task<IResult> SendReply(Guid id, Reply input, EllamDbContext db, IConfiguration config, ClaimsPrincipal user, CancellationToken ct)
    {
        var original = await db.CommunicationMessages.AsNoTracking().SingleOrDefaultAsync(m =>
            m.Id == id && m.Direction == "Inbound" && m.ThreadKey != null && m.ExternalId != null && m.Status != "Closed",ct);
        if (original?.ChannelId is not Guid channelId) return Results.NotFound();
        if (original.CreatedAt < DateTimeOffset.UtcNow.AddHours(-24))
            return Results.BadRequest(new { error = "مهلت پاسخ مستقیم ۲۴ ساعته تمام شده است." });
        return await Dispatch(channelId,new(original.Sender, original.Subject, input.Content, input.ClientRequestId ?? Guid.Empty, input.MediaType, input.MediaUrl),
            original,db,config,user,ct);
    }

    static Task<IResult> Send(Guid id, Outgoing input, EllamDbContext db, IConfiguration config, ClaimsPrincipal user, CancellationToken ct)
        => Dispatch(id,input,null,db,config,user,ct);

    static async Task<IResult> Dispatch(Guid id, Outgoing input, CommunicationMessage? original, EllamDbContext db,
        IConfiguration config, ClaimsPrincipal user, CancellationToken ct, bool prepareSms = false)
    {
        var actor = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor == null) return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(input.Content) || input.Content.Length > 10000 ||
            input.Subject?.Length > 200 || input.Subject?.Any(char.IsControl) == true ||
            string.IsNullOrWhiteSpace(input.Recipient) || input.Recipient.Length > 254 || input.Recipient.Any(char.IsControl) ||
            input.ClientRequestId == Guid.Empty)
            return Results.BadRequest(new { error = "گیرنده، متن یا شناسه درخواست معتبر نیست." });
        var recipient = input.Recipient.Trim();
        var account = Account(config,id);
        var now = DateTimeOffset.UtcNow;
        var today = Midnight;
        var key = "send:" + input.ClientRequestId.ToString("N");
        // Claim the request before network I/O; no automatic retry after uncertain provider acceptance.
        await using var tx = await db.Database.BeginTransactionAsync(prepareSms || input.ContactId.HasValue ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted,ct);
        var row = await db.CommunicationChannels.FromSqlInterpolated(
            $"SELECT * FROM [CommunicationChannels] WITH (UPDLOCK,HOLDLOCK) WHERE Id = {id}").SingleOrDefaultAsync(ct);
        if (row is null || row.Status != "Active" || row.Direction == "Inbound" || row.Type is "Manual" or "WebForm" || !Configured(row,account))
            return Results.BadRequest(new { error = "کانال برای ارسال آماده نیست." });
        var independentSms = original == null && row.Type == "Sms";
        if (!independentSms && (prepareSms || input.ContactId.HasValue || input.Purpose != null))
            return Results.BadRequest(new { error = "نوع کانال با درخواست تطابق ندارد." });
        if ((input.MediaType != null || input.MediaUrl != null) &&
            (row.Type != "WhatsApp" || account["BridgeUrl"] != null || input.MediaType is not ("image" or "document") ||
             input.Content.Length > 1024 || input.MediaUrl?.Length > 2048 || !Uri.TryCreate(input.MediaUrl,UriKind.Absolute,out var url) ||
             url.Scheme != "https" || url.UserInfo.Length != 0 || url.IsLoopback))
            return Results.BadRequest(new { error = "برای پیوست واتساپ، لینک عمومی HTTPS و توضیح حداکثر ۱۰۲۴ نویسه لازم است." });
        if (original == null && (row.Type == "LiveChat" || !account.GetSection("AllowedRecipients").GetChildren()
            .Any(c => string.Equals(c.Value, recipient, StringComparison.Ordinal))))
            return Results.BadRequest(new { error = "گیرنده در فهرست مجاز این حساب نیست." });
        if (original != null && (row.Direction != "Both" || row.Type == "LiveChat" && !original.ExternalId!.StartsWith("site:")))
            return Results.BadRequest(new { error = "پاسخ به این پیام مجاز نیست." });
        if (row.Type is "Phone" or "Sms" or "WhatsApp")
        {
            var number = recipient.TrimStart('+');
            if (await db.Contacts.AnyAsync(c => c.DoNotContact && (c.BusinessPhone == number || c.BusinessPhone == recipient),ct))
                return Results.BadRequest(new { error = "این شماره در فهرست عدم تماس قرار دارد." });
        }
        if (row.WorkStart != null && row.WorkEnd != null)
        {
            var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,Tehran).DateTime);
            if (!local.IsBetween(TimeOnly.Parse(row.WorkStart,CultureInfo.InvariantCulture),TimeOnly.Parse(row.WorkEnd,CultureInfo.InvariantCulture)))
                return Results.BadRequest(new { error = "اکنون خارج از ساعت فعالیت کانال است." });
        }
        var sent = db.CommunicationMessages.Where(m => m.ChannelId == id && m.Direction == "Outbound" && m.ExternalId != null && !m.ExternalId.StartsWith("sms:") && !m.ExternalId.StartsWith("campaign:"));
        if (await sent.AnyAsync(m => m.ExternalId == key,ct))
            return Results.Conflict(new {error = "این درخواست قبلاً ثبت شده است. صندوق خروجی را بررسی کنید."});
        var cutoff = now.AddSeconds(-row.IntervalSeconds);
        if (await sent.CountAsync(m => m.CreatedAt >= today,ct) >= row.DailyLimit || await sent.AnyAsync(m => m.CreatedAt > cutoff,ct))
            return Results.Json(new { error = "سقف روزانه یا فاصله زمانی مجاز ارسال رعایت نشده است." },statusCode:429);
        var subject = string.IsNullOrWhiteSpace(input.Subject) ? row.Name : input.Subject.Trim();
        CommunicationMessage message;
        if (independentSms)
        {
            var pendingKey = "sms:" + input.ClientRequestId.ToString("N");
            var draft = await db.CommunicationMessages.SingleOrDefaultAsync(m => m.ChannelId == id && m.ExternalId == pendingKey, ct);
            if (!await CanText(db, input, recipient, ct))
                return Results.BadRequest(new { error = "شماره باید متعلق به مخاطب، بدون منع تماس و دارای رضایت فعال پیامک برای همین هدف باشد." });
            if (prepareSms)
            {
                if (draft != null) return Results.Conflict(new { error = "این درخواست قبلاً ثبت شده است." });
                draft = new CommunicationMessage {
                    ChannelId = id, ContactId = input.ContactId, ThreadKey = Hash(recipient), Sender = recipient,
                    Subject = subject, Content = input.Content.Trim(), Direction = "Outbound", Status = "Draft",
                    CreatedBy = actor, ExternalId = pendingKey
                };
                db.CommunicationMessages.Add(draft);
                db.CommunicationReceipts.Add(new() { MessageId = draft.Id, ActorId = actor, Kind = "SmsConsent", Status = "Prepared", Details = input.Purpose! });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { draft.Id, enabled = SmsPolicy.Enabled(account["EnableIndependentSms"]) });
            }
            if (!SmsPolicy.Enabled(account["EnableIndependentSms"]))
                return Results.Conflict(new { error = "ارسال مستقل پیامک برای این حساب غیرفعال است." });
            if (draft == null || !SmsPolicy.Matches(draft, actor, input.ContactId, recipient, subject, input.Content.Trim(), now))
                return Results.Conflict(new { error = "درخواست متوقف، منقضی یا تغییر کرده است. بررسی رضایت را دوباره انجام دهید." });
            var purpose = await db.CommunicationReceipts.Where(r => r.MessageId == draft.Id && r.Kind == "SmsConsent" && r.Status == "Prepared")
                .Select(r => r.Details).SingleOrDefaultAsync(ct);
            if (purpose != input.Purpose) return Results.Conflict(new { error = "هدف پیام تغییر کرده است." });
            message = draft;
            message.Status = "Sending";
            message.ExternalId = key;
            message.CreatedAt = message.UpdatedAt = DateTimeOffset.UtcNow;
            message.Revision++;
        }
        else
        {
            message = new CommunicationMessage {
                ChannelId = id, ThreadKey = original?.ThreadKey ?? Hash(recipient), ReplyToId = original?.Id,
                Sender = recipient, Subject = subject,
                Direction = "Outbound", Status = "Sending", Content = input.Content.Trim() + (input.MediaUrl == null ? "" : "\n" + input.MediaUrl), CreatedBy = actor, ExternalId = key
            };
            db.CommunicationMessages.Add(message);
        }
        if (row.Type == "Sms" && !string.IsNullOrWhiteSpace(account["BridgeUrl"]) && account["DeliverySecret"] is {Length: >= 32})
            db.CommunicationReceipts.Add(new() {MessageId=message.Id,ActorId=actor,Kind="BridgeDelivery",Status="Reserved"});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return await SubmitReserved(db,row,message,actor,account,input,ChannelTransport.Default);
    }

    private static async Task<IResult> SubmitReserved(EllamDbContext db, CommunicationChannel row, CommunicationMessage message,
        string actor, IConfigurationSection account, Outgoing input, ChannelTransport transport)
    {
        var recipient = message.Sender;
        var id = row.Id;
        string details;
        bool accepted;
        try
        {
            details = row.Type == "LiveChat" ? "پاسخ در گفتگوی سایت ثبت شد." :
                await transport.Execute(row.Type,account,new ChannelTransport.Outgoing(recipient,message.Subject,input.Content!.Trim(),input.MediaType,input.MediaUrl,message.Id),CancellationToken.None);
            accepted = true;
        }
        catch (Exception)
        {
            accepted = false;
            details = "پذیرش تأیید نشد. پیش از تلاش مجدد وضعیت را نزد ارائه‌دهنده بررسی کنید.";
        }
        // A signed callback may precede the synchronous response. Never roll back terminal delivery.
        db.Entry(message).State = EntityState.Detached;
        await using var outcome = await db.Database.BeginTransactionAsync(CancellationToken.None);
        message = await LockedMessage(db, id, message.Id, CancellationToken.None) ?? throw new InvalidOperationException();
        if (message.Status == "Sending")
        {
            message.Status = accepted ? "Sent" : "Unconfirmed";
            message.Revision++;
            message.UpdatedAt = DateTimeOffset.UtcNow;
        }
        db.CommunicationReceipts.Add(new() { MessageId = message.Id, ActorId = actor,
            Kind = row.Type, Status = accepted ? "Accepted" : "Unconfirmed", Details = details });
        await db.SaveChangesAsync(CancellationToken.None);
        await outcome.CommitAsync(CancellationToken.None);
        await db.CommunicationChannels.Where(c => c.Id == id).ExecuteUpdateAsync(setters =>
            setters.SetProperty(c => c.LastError, message.Status == "Unconfirmed" ? details : (string?)null),CancellationToken.None);
        if (message.Status == "Undeliverable") return Results.Json(new {error="درگاه عدم تحویل پیام را تأیید کرد."},statusCode:502);
        return message.Status is "Sent" or "Delivered" ? Results.Ok(new { message = row.Type == "LiveChat" ? details : "درخواست توسط سرویس پذیرفته شد.", message.Id })
            : Results.Json(new { error = details },statusCode:502);
    }
}
