using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Globalization;
using System.Security.Claims;

namespace EllamAPI;

public static partial class ChannelGateway
{
    internal sealed record Prepare(int Revision,Guid ChannelId,Guid[]? ContactIds);
    internal sealed record Decision(int Revision,string? Confirmation);

    // Copy the account before validating it. Hot reload must not switch destinations after reservation.
    static IConfigurationSection FrozenAccount(IConfiguration config,Guid channelId)
    {
        var section=Account(config,channelId);
        return new ConfigurationBuilder().AddInMemoryCollection(section.AsEnumerable()).Build().GetSection(section.Path);
    }

    static string Fingerprint(IConfigurationSection account) =>
        Hash(string.Join("\n",account["BridgeUrl"],account["BridgeSecret"],account["DeliverySecret"]));

    static async Task<CommunicationChannel?> SmsChannel(EllamDbContext db,Guid channelId,CancellationToken ct) =>
        await db.CommunicationChannels.FromSqlInterpolated(
            $"SELECT * FROM CommunicationChannels WITH (UPDLOCK,HOLDLOCK) WHERE Id={channelId}").SingleOrDefaultAsync(ct);

    static IQueryable<Reservation> ActiveReservations(EllamDbContext db,Guid id,DateTimeOffset now) =>
        Reservations(db).Where(r=>r.CampaignId==id && r.ReleasedAt==null && (r.ReservedAt!=null || r.ExpiresAt>now));

    static async Task<IResult> PrepareCampaign(Guid id,Prepare input,EllamDbContext db,IConfiguration config,
        ClaimsPrincipal principal,CancellationToken ct)
    {
        var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var campaign=await CampaignDelivery.Lock(db,id,ct);
        var settings=await CampaignDelivery.Settings(db,ct);
        if(campaign==null) return Results.NotFound();
        if(config.GetValue<bool>("Communications:CampaignsPaused") || await IsPaused(db,campaign,ct))
            return Results.Conflict(new {error="ارسال پیامک کمپین متوقف است."});
        if(!CampaignDelivery.Valid(input.ContactIds,settings.MaxSandboxRecipients)) return Results.BadRequest();
        if(campaign.ProviderMode!="manual-sms" || campaign.Revision!=input.Revision ||
            !await CampaignDelivery.Reviewed(db,campaign,settings,ct) || !CampaignDelivery.Within(campaign,settings,DateTimeOffset.UtcNow))
            return Results.Conflict(new {error="نسخه، مجوز آماده‌سازی یا بازهٔ زمانی کمپین معتبر نیست."});
        var channel=await SmsChannel(db,input.ChannelId,ct);
        var account=FrozenAccount(config,input.ChannelId);
        if(channel==null || CampaignPrice(channel,account,settings.CurrencyCode) is not decimal cost)
            return Results.Conflict(new {error="کانال پیامک برای کمپین آماده نیست."});
        var now=DateTimeOffset.UtcNow;
        var expires=now.AddMinutes(10);
        var fingerprint=Fingerprint(account);
        var existing=await ActiveReservations(db,id,now).ToListAsync(ct);
        var total=existing.Sum(x=>x.EstimatedCost);
        var reserved=existing.Select(x=>x.DestinationHash).ToHashSet();
        if(existing.Any(x=>x.CurrencyCode!=settings.CurrencyCode)) return Results.Conflict(new {error="ارز کمپین تغییر کرده است."});
        var ids=input.ContactIds!;
        var members=await (await CampaignDelivery.Members(db,campaign,ct)).Where(x=>ids.Contains(x.Id)).ToListAsync(ct);
        var allowed=account.GetSection("AllowedRecipients").GetChildren().Select(x=>x.Value).OfType<string>()
            .Where(SmsPolicy.ValidDestination).ToArray();
        var prepared=0;
        foreach(var contact in members)
        {
            var number=allowed.FirstOrDefault(x=>SmsPolicy.OwnsPhone(contact.BusinessPhone,x));
            if(number==null) continue;
            var destination=Hash(SmsPolicy.Canonical(number));
            if(reserved.Contains(destination)) continue;
            var message=new CommunicationMessage {ChannelId=channel.Id,ContactId=contact.Id,Sender=number,
                CreatedBy=actor,Subject=campaign.Name,Content=campaign.MessageContent,ThreadKey=Hash(number),
                Direction="Outbound",Status="Draft"};
            var outgoing=new Outgoing(number,message.Subject,message.Content,message.Id,ContactId:contact.Id,Purpose:campaign.Purpose);
            if(!await CanText(db,outgoing,number,ct)) continue;
            total+=cost;
            if(total>campaign.Budget) return Results.Conflict(new {error="هزینهٔ برآوردی درخواست از بودجهٔ باقی‌مانده بیشتر است."});
            reserved.Add(destination);
            message.ExternalId="campaign:"+message.Id.ToString("N");
            db.CommunicationMessages.Add(message);
            db.CommunicationReceipts.Add(new(){MessageId=message.Id,Kind="Campaign",Status="Prepared",ActorId=actor});
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE CampaignSmsReservations SET ReleasedAt={now} WHERE CampaignId={id} AND DestinationHash={destination}
                    AND ReleasedAt IS NULL AND ReservedAt IS NULL AND ExpiresAt<={now};
                INSERT CampaignSmsReservations(MessageId,CampaignId,CampaignRevision,ContactId,ChannelRevision,AccountHash,
                    DestinationHash,EstimatedCost,CurrencyCode,ExpiresAt)
                VALUES ({message.Id},{id},{input.Revision},{contact.Id},{channel.Revision},{fingerprint},{destination},{cost},{settings.CurrencyCode},{expires})
                """,ct);
            prepared++;
        }
        if(prepared==0) return Results.Conflict(new {error="هیچ شمارهٔ تازه با رضایت معتبر در فهرست مجاز کانال یافت نشد."});
        await tx.CommitAsync(ct);
        return Results.Ok(new {prepared,skipped=ids.Length-prepared,estimatedCost=cost*prepared});
    }

    static async Task<IResult> CancelCampaign(Guid id,Guid messageId,Decision input,ClaimsPrincipal principal,EllamDbContext db,CancellationToken ct)
    {
        var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(await CampaignDelivery.Lock(db,id,ct)==null) return Results.NotFound();
        if(!await Reservations(db).AnyAsync(r=>r.CampaignId==id && r.MessageId==messageId &&
            r.CampaignRevision==input.Revision && r.ReservedAt==null,ct)) return Results.Conflict();
        var m=await db.CommunicationMessages.SingleOrDefaultAsync(x=>x.Id==messageId && x.Status=="Draft",ct);
        if(m==null) return Results.Conflict();
        m.Status="Closed"; m.UpdatedAt=DateTimeOffset.UtcNow; m.Revision++;
        db.CommunicationReceipts.Add(new(){MessageId=messageId,ActorId=actor,Kind="Campaign",Status="Stopped"});
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE CampaignSmsReservations SET ReleasedAt={m.UpdatedAt} WHERE MessageId={messageId} AND ReleasedAt IS NULL",ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new {messageId});
    }

    static async Task<IResult> ConfirmCampaign(Guid id,Guid messageId,Decision input,ClaimsPrincipal principal,
        EllamDbContext db,IConfiguration config,ChannelTransport transport,CancellationToken ct)
    {
        var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        if(input.Confirmation!="SEND_SMS") return Results.BadRequest(new {error="تأیید جداگانهٔ ارسال پیامک لازم است."});
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var c=await CampaignDelivery.Lock(db,id,ct);
        var settings=await CampaignDelivery.Settings(db,ct);
        if(c==null || c.ProviderMode!="manual-sms" || c.Revision!=input.Revision || !await CampaignDelivery.Reviewed(db,c,settings,ct))
            return Results.Conflict(new {error="نسخهٔ بازبینی‌شده دیگر معتبر نیست."});
        if(config.GetValue<bool>("Communications:CampaignsPaused") || await IsPaused(db,c,ct))
            return Results.Conflict(new {error="ارسال پیامک کمپین متوقف است."});
        var r=await Reservations(db).SingleOrDefaultAsync(x=>x.MessageId==messageId && x.CampaignId==id && x.CampaignRevision==c.Revision,ct);
        if(r==null || r.ReservedAt!=null || r.ReleasedAt!=null) return Results.Conflict(new {error="این درخواست بسته شده یا قبلاً در اختیار درگاه قرار گرفته است."});
        var m=await db.CommunicationMessages.SingleAsync(x=>x.Id==messageId,ct);
        if(m.CreatedBy!=actor) return Results.Forbid();
        if(m.ChannelId is not Guid channelId || m.ContactId!=r.ContactId || m.Status!="Draft" || m.Direction!="Outbound" ||
            m.ExternalId!="campaign:"+messageId.ToString("N") || m.Content!=c.MessageContent || m.Subject!=c.Name ||
            r.DestinationHash!=Hash(SmsPolicy.Canonical(m.Sender))) return Results.Conflict();
        var channel=await SmsChannel(db,channelId,ct);
        var account=FrozenAccount(config,channelId);
        var outgoing=new Outgoing(m.Sender,m.Subject,m.Content,m.Id,ContactId:r.ContactId,Purpose:c.Purpose);
        if(channel==null || channel.Revision!=r.ChannelRevision || Fingerprint(account)!=r.AccountHash ||
            CampaignPrice(channel,account,settings.CurrencyCode)!=r.EstimatedCost || r.CurrencyCode!=settings.CurrencyCode ||
            !account.GetSection("AllowedRecipients").GetChildren().Any(x=>x.Value==m.Sender) ||
            !await (await CampaignDelivery.Members(db,c,ct)).AnyAsync(x=>x.Id==r.ContactId,ct) ||
            !await CanText(db,outgoing,m.Sender,ct))
            return Results.Conflict(new {error="مجوز تماس، شماره، گروه یا تنظیمات درگاه تغییر کرده است."});
        var now=DateTimeOffset.UtcNow;
        var local=TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,Tehran).DateTime);
        if(r.ExpiresAt<=now || !CampaignDelivery.Within(c,settings,now) ||
            channel.WorkStart!=null && channel.WorkEnd!=null &&
            !local.IsBetween(TimeOnly.Parse(channel.WorkStart,CultureInfo.InvariantCulture),TimeOnly.Parse(channel.WorkEnd,CultureInfo.InvariantCulture)))
            return Results.Conflict(new {error="مهلت تأیید گذشته یا اکنون خارج از زمان مجاز است."});
        var active=ActiveReservations(db,id,now);
        if(await active.AnyAsync(x=>x.CurrencyCode!=settings.CurrencyCode,ct) ||
            await active.SumAsync(x=>x.EstimatedCost,ct)>c.Budget) return Results.Conflict(new {error="بودجهٔ کمپین کافی نیست."});
        var sent=db.CommunicationMessages.Where(x=>x.ChannelId==channelId && x.Direction=="Outbound" &&
            x.ExternalId!=null && !x.ExternalId.StartsWith("sms:") && !x.ExternalId.StartsWith("campaign:"));
        var cutoff=now.AddSeconds(-channel.IntervalSeconds);
        if(await sent.CountAsync(x=>x.CreatedAt>=Midnight,ct)>=channel.DailyLimit || await sent.AnyAsync(x=>x.CreatedAt>cutoff,ct))
            return Results.Json(new {error="سقف روزانه یا فاصلهٔ زمانی کانال اجازهٔ ارسال نمی‌دهد."},statusCode:429);
        if(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE CampaignSmsReservations SET ReservedAt=SYSDATETIMEOFFSET()
            WHERE MessageId={messageId} AND ReservedAt IS NULL AND ReleasedAt IS NULL AND ExpiresAt>SYSDATETIMEOFFSET()
            """,ct)!=1) return Results.Conflict();
        m.Status="Sending"; m.ExternalId="send:"+m.Id.ToString("N"); m.Revision++;
        m.CreatedAt=m.UpdatedAt=now;
        db.CommunicationReceipts.Add(new(){MessageId=m.Id,ActorId=actor,Kind="BridgeDelivery",Status="Reserved"});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await SubmitReserved(db,channel,m,actor,account,outgoing,transport);
    }
}
