using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Security.Claims;
using System.Text.Json;

namespace EllamAPI;

internal static class CampaignDelivery
{
    internal sealed record Send(string? Confirmation, Guid[]? ContactIds, int Revision, DateTimeOffset? ScheduledAt);
    internal sealed record Control(int Revision, string? Action);
    internal static void Map(RouteGroupBuilder campaigns)
    {
        campaigns.MapGet("/{id:guid}/delivery-status", Status)
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner,AppRoles.Admin,AppRoles.Sales,AppRoles.Auditor));
        var admin = campaigns.MapGroup("/{id:guid}").RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        admin.MapGet("/audience", Audience);
        admin.MapPost("/sandbox-send", Enqueue);
        admin.MapPost("/sandbox-control", Change);
        ChannelGateway.MapCampaignSms(admin);
    }

    internal static Task<Campaign?> Lock(EllamDbContext db, Guid id, CancellationToken ct) =>
        db.Campaigns.FromSqlInterpolated($"SELECT * FROM Campaigns WITH (UPDLOCK,HOLDLOCK) WHERE Id={id}").SingleOrDefaultAsync(ct);

    internal static async Task<WorkspaceConfiguration> Settings(EllamDbContext db, CancellationToken ct) =>
        await db.WorkspaceConfigurations.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==1,ct) ?? new();

    internal static async Task<bool> Reviewed(EllamDbContext db, Campaign c, WorkspaceConfiguration settings, CancellationToken ct)
    {
        if (c.Status != CampaignStatus.Review || c.ProviderMode is not ("sandbox" or "manual-sms") ||
            c.DeliveryChannel != PermissionChannel.Sms || c.ProductId == null || c.AudienceSegmentId == null ||
            c.Budget is null or <= 0 || c.Budget > settings.MaxCampaignBudget || c.StartsOn == null || c.EndsOn == null ||
            string.IsNullOrWhiteSpace(c.MessageContent) || string.IsNullOrWhiteSpace(c.Purpose)) return false;
        var json = await db.CampaignEvents.AsNoTracking().Where(e => e.CampaignId == c.Id &&
            e.Action == "ContentReviewAcknowledged" && e.Revision == c.Revision).Select(e=>e.SnapshotJson).FirstOrDefaultAsync(ct);
        if (json == null) return false;
        // Submission and content acknowledgement each increment the draft revision.
        var expected = new CampaignDraftSnapshot(c.Id,c.Revision-2,c.Name,c.Product,c.Audience,c.Goal,c.Channel,
            c.Budget,c.StartsOn,c.EndsOn,c.ProductId,c.Purpose,c.DeliveryChannel,c.MessageContent,c.ProductUpdatedAt,
            c.AudienceSegmentId,c.ProviderMode=="manual-sms");
        int segmentRevision;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.Deserialize<CampaignDraftSnapshot>() != expected ||
                !root.TryGetProperty("SegmentRevision",out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out segmentRevision) ||
                !root.TryGetProperty("TimeZoneId",out var zone) || zone.GetString()!=settings.TimeZoneId ||
                !root.TryGetProperty("CurrencyCode",out var currency) || currency.GetString()!=settings.CurrencyCode) return false;
        }
        catch (JsonException) { return false; }
        return await db.CustomerSegments.AnyAsync(s=>s.Id==c.AudienceSegmentId && s.Status=="Active" && s.Revision==segmentRevision &&
            (s.ProductId==null || s.ProductId==c.ProductId),ct) &&
            await db.Products.AnyAsync(p=>p.Id==c.ProductId && p.Status==ProductStatus.Active && p.UpdatedAt==c.ProductUpdatedAt,ct);
    }

    internal static bool Within(Campaign c, WorkspaceConfiguration settings, DateTimeOffset at)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZoneId,out var zone)) return false;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at,zone).DateTime);
        return date >= c.StartsOn && date <= c.EndsOn;
    }

    internal static async Task<IQueryable<Contact>> Members(EllamDbContext db, Campaign c, CancellationToken ct)
    {
        var group = await db.CustomerSegments.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==c.AudienceSegmentId && x.Status=="Active",ct);
        var people = db.Contacts.AsNoTracking();
        // An internal search can narrow a segment. Never expand a draft to the whole segment.
        var snapshot = await db.ProspectRecords.AsNoTracking().Where(r => r.CampaignId == c.Id)
            .Select(r => r.ContactIdsJson).SingleOrDefaultAsync(ct);
        if (snapshot != null)
        {
            var selected = JsonSerializer.Deserialize<Guid[]>(snapshot) ?? [];
            people = people.Where(person => selected.Contains(person.Id) && !person.DoNotContact);
        }
        if (group == null) return people.Where(x=>false);
        var categories = JsonSerializer.Deserialize<Guid[]>(group.CategoryIdsJson) ?? [];
        var cities = JsonSerializer.Deserialize<string[]>(group.CitiesJson) ?? [];
        var provinces = JsonSerializer.Deserialize<string[]>(group.ProvincesJson) ?? [];
        if (categories.Length==0 && group.CategoryId is Guid category) categories=[category];
        if (cities.Length==0 && group.City!="") cities=[group.City];
        if (provinces.Length==0 && group.Province!="") provinces=[group.Province];
        var unrestricted = categories.Length+provinces.Length+cities.Length==0 && group.PartyType=="";
        var orgs = db.Organizations.Where(o=>o.MergedIntoOrganizationId==null);
        if (categories.Length>0) orgs=orgs.Where(o=>o.CategoryId.HasValue && categories.Contains(o.CategoryId.Value));
        if (cities.Length>0) orgs=orgs.Where(o=>cities.Contains(o.City));
        if (provinces.Length>0) orgs=orgs.Where(o=>provinces.Contains(o.Province!));
        if (group.PartyType!="") orgs=orgs.Where(o=>o.PartyType==group.PartyType);
        return people.Where(x=>(unrestricted && x.OrganizationId==null) || orgs.Any(o=>o.Id==x.OrganizationId));
    }

    static async Task<IResult> Audience(Guid id,int page,string? search,EllamDbContext db,IContactConsentEvaluator consent,
        IConfiguration config,CancellationToken ct)
    {
        if (page is <1 or >1000000 || search?.Length>100) return Results.BadRequest();
        var c=await db.Campaigns.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct);
        if(c==null) return Results.NotFound();
        var settings=await Settings(db,ct);
        var term=search?.Trim() ?? "";
        var query=from person in await Members(db,c,ct)
                  join organization in db.Organizations on person.OrganizationId equals organization.Id into orgs
                  from org in orgs.DefaultIfEmpty()
                  where term=="" || person.Name.Contains(term) || org.Name.Contains(term)
                  select new {person.Id,person.Name,organization=org.Name};
        var rows=await query.OrderBy(x=>x.Name).ThenBy(x=>x.Id).Skip((page-1)*20).Take(20).ToListAsync(ct);
        var items=new List<object>();
        foreach(var row in rows)
        {
            var verdict=await consent.Evaluate(row.Id,PermissionChannel.Sms,c.Purpose,ct);
            var reason=verdict switch {
                ConsentEvaluation.Allowed => "", ConsentEvaluation.Suppressed => "منع تماس",
                ConsentEvaluation.Revoked => "رضایت لغو شده", ConsentEvaluation.Ambiguous => "رضایت مبهم",
                _ => "فاقد رضایت پیامک برای این هدف"
            };
            items.Add(new {row.Id,row.Name,row.organization,eligible=verdict==ConsentEvaluation.Allowed,reason});
        }
        var reviewed=await Reviewed(db,c,settings,ct);
        return Results.Ok(new {items,total=await query.CountAsync(ct),maxRecipients=settings.MaxSandboxRecipients,
            enabled=settings.SandboxCampaignsEnabled,settings.TimeZoneId,reviewed,
            channels=await ChannelGateway.CampaignChannels(db,c,settings,config,ct)});
    }

    internal static bool Valid(Guid[]? ids,int max) => ids is {Length:>0} && ids.Length<=max &&
        !ids.Contains(Guid.Empty) && ids.Distinct().Count()==ids.Length;

    static async Task<IResult> Enqueue(Guid id, Send request, ClaimsPrincipal user, EllamDbContext db,
        IContactConsentEvaluator consent, IJobQueue queue, CancellationToken ct)
    {
        var actor=user.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var c=await Lock(db,id,ct);
        if(c==null) return Results.NotFound();
        var settings=await Settings(db,ct);
        if(!settings.SandboxCampaignsEnabled) return Results.Conflict(new {error="اجرای آزمایشی غیرفعال است."});
        if(request.Confirmation!="SANDBOX_ONLY" || !Valid(request.ContactIds,settings.MaxSandboxRecipients))
            return Results.BadRequest(new {error="تأیید یا تعداد مخاطبان معتبر نیست."});
        if(c.Revision!=request.Revision || !await Reviewed(db,c,settings,ct))
            return Results.Conflict(new {error="وضعیت کمپین، محصول، گروه هدف یا تنظیمات تغییر کرده است. بازبینی مجدد لازم است."});
        var now=DateTimeOffset.UtcNow;
        var at=request.ScheduledAt?.ToUniversalTime() ?? now;
        if(at<now.AddMinutes(-1) || !Within(c,settings,at) || at<now && !Within(c,settings,now))
            return Results.BadRequest(new {error="زمان اجرا باید در بازهٔ کمپین و در آینده باشد."});
        var ids=request.ContactIds!;
        var members=await (await Members(db,c,ct)).Where(x=>ids.Contains(x.Id)).Select(x=>x.Id).ToListAsync(ct);
        var previous=await db.CampaignRecipients.Where(x=>x.CampaignId==id && x.CampaignRevision==c.Revision)
            .Select(x=>x.ContactId).ToListAsync(ct);
        var created=0;
        var duplicates=0;
        foreach(var contact in members)
        {
            if(previous.Contains(contact)) {duplicates++; continue;}
            if(await consent.Evaluate(contact,PermissionChannel.Sms,c.Purpose,ct)!=ConsentEvaluation.Allowed) continue;
            var key=$"sandbox:{id:N}:{c.Revision}:{contact:N}";
            var row=new CampaignRecipient {CampaignId=id,CampaignRevision=c.Revision,ContactId=contact,
                ChannelAddress="sandbox:"+contact.ToString("N"),Purpose=c.Purpose,IdempotencyKey=key};
            db.CampaignRecipients.Add(row);
            db.CampaignRecipientEvents.Add(new(){RecipientId=row.Id,Action="Queued",ActorId=actor});
            await queue.EnqueueAsync(CampaignSandboxDeliveryHandler.Kind,key,row.Id.ToString("D"),at,ct);
            created++;
        }
        if(created+duplicates==0) return Results.Conflict(new {error="مخاطب مجاز در گروه هدف یافت نشد."});
        if(created>0 && previous.Count+created>settings.MaxSandboxRecipients)
            return Results.Conflict(new {error="سقف مخاطبان این نسخه تکمیل شده است."});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Accepted(value:new {queued=created,skippedAsDuplicate=duplicates,blocked=ids.Length-created-duplicates,scheduledAt=at,provider="sandbox"});
    }

    static async Task<IResult> Change(Guid id,Control input,ClaimsPrincipal user,EllamDbContext db,CancellationToken ct)
    {
        var actor=user.FindFirstValue(ClaimTypes.NameIdentifier);
        if(actor==null) return Results.Unauthorized();
        if(input.Action is not ("pause" or "resume" or "cancel")) return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var c=await Lock(db,id,ct);
        if(c==null) return Results.NotFound();
        if(input.Action!="cancel" && c.Revision!=input.Revision) return Results.Conflict();
        if(input.Action=="resume")
        {
            var settings=await Settings(db,ct);
            if(!settings.SandboxCampaignsEnabled || !await Reviewed(db,c,settings,ct))
                return Results.Conflict(new {error="پیش‌نیازهای اجرا تغییر کرده‌اند."});
        }
        var rows=await (from r in db.CampaignRecipients join j in db.QueuedJobs on r.IdempotencyKey equals j.IdempotencyKey
                        where r.CampaignId==id && r.CampaignRevision==input.Revision && j.Kind==CampaignSandboxDeliveryHandler.Kind &&
                            ((r.Status=="Queued" && j.Status==QueuedJobStatus.Pending && input.Action!="resume") ||
                             (r.Status=="Paused" && j.Status==QueuedJobStatus.Paused && input.Action!="pause"))
                        select new {r,j}).ToListAsync(ct);
        foreach(var pair in rows)
        {
            var r=pair.r; var j=pair.j;
            r.Status=input.Action=="pause"?"Paused":input.Action=="resume"?"Queued":"Cancelled";
            j.Status=input.Action=="pause"?QueuedJobStatus.Paused:input.Action=="resume"?QueuedJobStatus.Pending:QueuedJobStatus.Cancelled;
            if(input.Action=="cancel") j.CompletedAt=DateTimeOffset.UtcNow;
            db.CampaignRecipientEvents.Add(new(){RecipientId=r.Id,Action=r.Status,ActorId=actor});
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new {changed=rows.Count});
    }

    static async Task<IResult> Status(Guid id,int? page,int? pageSize,string? status,EllamDbContext db,CancellationToken ct)
    {
        var current=page??1; var size=pageSize??20;
        if(current is <1 or >1000000 || size is <1 or >100 || status?.Length>30) return Results.BadRequest();
        var campaign=await db.Campaigns.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct);
        if(campaign==null) return Results.NotFound();
        var query=from r in db.CampaignRecipients
                  join j in db.QueuedJobs.Where(x=>x.Kind==CampaignSandboxDeliveryHandler.Kind) on r.IdempotencyKey equals j.IdempotencyKey into jobs
                  from j in jobs.DefaultIfEmpty()
                  join person in db.Contacts on r.ContactId equals person.Id
                  where r.CampaignId==id
                  select new {r.Id,r.CampaignRevision,r.CreatedAt,r.SubmittedAt,r.ErrorCode,r.ProviderReference,
                    status=r.Status=="Queued" && (j==null || j.Status==QueuedJobStatus.NeedsReview || j.Status==QueuedJobStatus.DeadLetter)
                        ?"NeedsReview":r.Status,contactName=person.Name,scheduledAt=(DateTimeOffset?)j.AvailableAt};
        // Keep simulation progress separate from the human review state of the content.
        var revision=campaign.Revision;
        var currentRows=await query.Where(x=>x.CampaignRevision==revision)
            .Select(x=>new {x.status,x.scheduledAt}).ToArrayAsync(ct);
        var now=DateTimeOffset.UtcNow;
        var hasQueued=currentRows.Any(x=>x.status=="Queued");
        var hasPaused=currentRows.Any(x=>x.status=="Paused");
        var phase=currentRows.Length==0
            ? await db.CampaignEvents.AnyAsync(e=>e.CampaignId==id && e.Revision==revision && e.Action=="ContentReviewAcknowledged",ct)
                ? "Reviewed" : campaign.Status.ToString()
            : currentRows.Any(x=>x.status=="Queued" && x.scheduledAt<=now) ? "Running"
            : hasQueued ? "Scheduled"
            : hasPaused ? "Paused"
            : currentRows.Any(x=>x.status=="NeedsReview") ? "NeedsReview"
            : currentRows.All(x=>x.status=="Cancelled") ? "Cancelled"
            : currentRows.All(x=>x.status!="SandboxAccepted") ? "Failed"
            : currentRows.All(x=>x.status=="SandboxAccepted") ? "Completed" : "Partial";
        var counts=await query.GroupBy(x=>x.status).Select(g=>new {status=g.Key,count=g.Count()}).ToListAsync(ct);
        if(!string.IsNullOrEmpty(status)) query=query.Where(x=>x.status==status);
        var items=await query.OrderByDescending(x=>x.CreatedAt).ThenBy(x=>x.Id).Skip((current-1)*size).Take(size).ToArrayAsync(ct);
        return Results.Ok(new {items,counts,phase,revision,hasPaused,hasQueued,total=await query.CountAsync(ct),page=current,pageSize=size,
            semantics="پذیرش آزمایشی به معنی تحویل واقعی نیست."});
    }
}
