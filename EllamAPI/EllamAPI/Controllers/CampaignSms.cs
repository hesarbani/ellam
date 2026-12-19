using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Globalization;
using System.Security.Claims;

namespace EllamAPI;

public static partial class ChannelGateway
{
    internal static void MapCampaignSms(RouteGroupBuilder admin)
    {
        admin.MapGet("/sms-drafts", Drafts);
        admin.MapPost("/sms-control", ControlSms);
        admin.MapPost("/prepare-sms", PrepareCampaign);
        admin.MapPost("/sms-drafts/{messageId:guid}/confirm", ConfirmCampaign);
        admin.MapPost("/sms-drafts/{messageId:guid}/cancel", CancelCampaign);
    }

    private sealed record Reservation(Guid MessageId,Guid CampaignId,int CampaignRevision,Guid ContactId,
        int ChannelRevision,string AccountHash,string DestinationHash,decimal EstimatedCost,string CurrencyCode,
        DateTimeOffset ExpiresAt,DateTimeOffset? ReservedAt,DateTimeOffset? ReleasedAt);

    private static IQueryable<Reservation> Reservations(EllamDbContext db) =>
        db.Database.SqlQuery<Reservation>($"SELECT * FROM dbo.CampaignSmsReservations");

    private static decimal? CampaignPrice(CommunicationChannel channel, IConfigurationSection account, string currency)
    {
        if(channel is not { Type:"Sms",Status:"Active",Direction:"Outbound" or "Both" } ||
            !Configured(channel,account) || !SmsPolicy.Enabled(account["EnableCampaignSms"]) ||
            account["DeliverySecret"] is not {Length:>=32} || account["CampaignCurrency"]!=currency ||
            !Uri.TryCreate(account["BridgeUrl"],UriKind.Absolute,out var url) || url.Scheme!="https" ||
            url.UserInfo!="" || url.IsLoopback || !decimal.TryParse(account["CampaignUnitCost"],NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out var amount) || amount<=0 || amount>1_000_000_000_000m || decimal.Round(amount,2)!=amount)
            return null;
        return amount;
    }

    internal static async Task<List<object>> CampaignChannels(EllamDbContext db,Campaign c,WorkspaceConfiguration settings,IConfiguration config,CancellationToken ct)
    {
        var channels=new List<object>();
        if(c.ProviderMode!="manual-sms" || config.GetValue<bool>("Communications:CampaignsPaused") || await IsPaused(db,c,ct)) return channels;
        foreach(var row in await db.CommunicationChannels.AsNoTracking().Where(x=>x.Type=="Sms" && x.Status=="Active").ToArrayAsync(ct))
            if(CampaignPrice(row,Account(config,row.Id),settings.CurrencyCode) is decimal unitCost)
                channels.Add(new {row.Id,row.Name,unitCost,settings.CurrencyCode});
        return channels;
    }

    static async Task<bool> IsPaused(EllamDbContext db, Campaign c, CancellationToken ct) =>
        (await db.CampaignEvents.Where(e=>e.CampaignId==c.Id && e.Revision==c.Revision &&
            (e.Action=="SmsPaused" || e.Action=="SmsResumed")).OrderByDescending(e=>e.OccurredAt)
            .ThenByDescending(e=>e.Id).Select(e=>e.Action).FirstOrDefaultAsync(ct))=="SmsPaused";

    static async Task<IResult> ControlSms(Guid id,CampaignDelivery.Control input,ClaimsPrincipal principal,EllamDbContext db,CancellationToken ct)
    {
        var actor=principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        if(input.Action is not ("pause" or "resume")) return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var c=await CampaignDelivery.Lock(db,id,ct);
        if(c==null || c.Revision!=input.Revision || c.ProviderMode!="manual-sms" || c.Status!=CampaignStatus.Review)
            return Results.Conflict();
        var pause=input.Action=="pause";
        if(pause!=await IsPaused(db,c,ct))
        {
            var previous=await db.CampaignEvents.Where(e=>e.CampaignId==id && e.Revision==c.Revision)
                .MaxAsync(e=>(DateTimeOffset?)e.OccurredAt,ct);
            var now=DateTimeOffset.UtcNow;
            db.CampaignEvents.Add(new(){CampaignId=id,Revision=c.Revision,ActorId=actor,Action=pause?"SmsPaused":"SmsResumed",
                OccurredAt=previous>=now?previous.Value.AddTicks(1):now});
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new {paused=pause});
    }

    private static async Task<IResult> Drafts(Guid id,int page,ClaimsPrincipal user,EllamDbContext db,IConfiguration config,CancellationToken ct)
    {
        if(page is <1 or >1000000) return Results.BadRequest();
        var actor=user.FindFirstValue(ClaimTypes.NameIdentifier);
        var campaign=await db.Campaigns.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id,ct);
        if(campaign==null) return Results.NotFound();
        var paused=await IsPaused(db,campaign,ct);
        var workspacePaused=config.GetValue<bool>("Communications:CampaignsPaused");
        var settings=await CampaignDelivery.Settings(db,ct);
        var now=DateTimeOffset.UtcNow;
        var active=ActiveReservations(db,id,now);
        var costs=await active.GroupBy(x=>x.CurrencyCode).Select(g=>new {currencyCode=g.Key,
            held=g.Sum(x=>x.ReservedAt==null?x.EstimatedCost:0m),
            submitted=g.Sum(x=>x.ReservedAt!=null?x.EstimatedCost:0m)}).ToArrayAsync(ct);
        var query=from r in Reservations(db)
                  join m in db.CommunicationMessages on r.MessageId equals m.Id
                  join channel in db.CommunicationChannels on m.ChannelId equals channel.Id
                  join person in db.Contacts on r.ContactId equals person.Id
                  join c in db.Campaigns on r.CampaignId equals c.Id
                  where r.CampaignId==id
                  select new {m.Id,channel=channel.Name,contactName=person.Name,m.Status,revision=r.CampaignRevision,
                    r.EstimatedCost,r.CurrencyCode,m.CreatedAt,r.ExpiresAt,m.Sender,
                    canSend=!paused && !workspacePaused && m.Status=="Draft" && m.CreatedBy==actor && r.CampaignRevision==c.Revision &&
                         r.ExpiresAt>DateTimeOffset.UtcNow && r.ReservedAt==null && r.ReleasedAt==null};
        var rows=await query.OrderByDescending(x=>x.CreatedAt).ThenBy(x=>x.Id).Skip((page-1)*20).Take(20).ToListAsync(ct);
        var items=rows.Select(x=>new {x.Id,x.channel,x.contactName,x.Status,x.revision,x.EstimatedCost,x.CurrencyCode,
            x.CreatedAt,x.ExpiresAt,x.canSend,maskedPhone="••••"+x.Sender[^Math.Min(x.Sender.Length,4)..]});
        return Results.Ok(new {items,total=await query.CountAsync(ct),paused,workspacePaused,costs,settings.CurrencyCode});
    }
}
