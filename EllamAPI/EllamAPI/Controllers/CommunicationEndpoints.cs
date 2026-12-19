using System.Security.Claims;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record ChannelInput(string? Name, string? Type, string? Direction, string? Status, string? Notes, int? Revision,
    int DailyLimit = 100, int IntervalSeconds = 2, string? WorkStart = null, string? WorkEnd = null, string? AssignedTo = null);
public sealed record MessageInput(Guid? ChannelId, Guid? ContactId, string? Direction, string? Status, string? Subject, string? Content, string? Sender, int? Revision);
public sealed record ReceiptInput(string? Status, string? Details);

public static class CommunicationEndpoints
{
    private static readonly string[] ChannelTypes = ["WebForm", "Email", "Sms", "Phone", "Manual", "Messaging", "WhatsApp", "Telegram", "Instagram", "Bale", "Eitaa", "Rubika", "LiveChat", "Webhook"];
    private static readonly string[] Directions = ["Inbound", "Outbound", "Both"];
    private static readonly string[] ChannelStatuses = ["Disconnected", "Configured", "Active", "Disabled"];
    private static readonly string[] MessageStatuses = ["Unread", "Read", "Draft", "Sent", "Failed", "Closed"];
    private static readonly string[] MessageDirections = ["Inbound", "Outbound"];

    public static void MapCommunicationEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/communications").RequireAuthorization();
        var staff = new[] { AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Auditor };
        var editors = new[] { AppRoles.Owner, AppRoles.Admin, AppRoles.Sales };
        var admins = new[] { AppRoles.Owner, AppRoles.Admin };

        app.MapGateways();
        api.MapGet("/channels", ChannelGateway.List)
            .RequireAuthorization(p => p.RequireRole(staff));
        api.MapPost("/channels", async (ChannelInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidChannel(input, creating: true)) return Results.BadRequest(new { error = "نام، نوع، جهت یا وضعیت کانال معتبر نیست؛ کانال‌های بیرونی تا اتصال واقعی غیرفعال می‌مانند." });
            var name = input.Name!.Trim();
            if (await db.CommunicationChannels.AnyAsync(x => x.Name == name, ct)) return Results.Conflict(new { error = "کانالی با این نام وجود دارد." });
            var actor = Actor(principal); if (actor is null) return Results.Unauthorized();
            var row = new CommunicationChannel { Name = name, Type = input.Type!, Direction = input.Direction!, Notes = input.Notes?.Trim() ?? "" };
            if (!ChannelGateway.Apply(row, input, app.Configuration)) return Results.BadRequest(new { error = "جهت، ساعت و محدودیت‌ها را بررسی کنید. حساب بیرونی را ابتدا غیرفعال ذخیره و سپس پیکربندی کنید." });
            db.CommunicationChannels.Add(row); db.CommunicationChannelEvents.Add(new CommunicationChannelEvent { ChannelId = row.Id, Action = "Created", ActorId = actor });
            await db.SaveChangesAsync(ct); return Results.Created($"/api/v1/communications/channels/{row.Id}", row);
        }).RequireAuthorization(p => p.RequireRole(admins));
        api.MapPut("/channels/{id:guid}", async (Guid id, ChannelInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidChannel(input, creating: false) || input.Revision is null or < 1) return Results.BadRequest(new { error = "اطلاعات یا نسخه کانال معتبر نیست." });
            var row = await db.CommunicationChannels.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            if (row.Revision != input.Revision) return Results.Conflict(new { error = "کانال هم‌زمان تغییر کرده است؛ فهرست را تازه کنید." });
            if (await db.CommunicationChannels.AnyAsync(x => x.Id != id && x.Name == input.Name!.Trim(), ct)) return Results.Conflict(new { error = "کانالی با این نام وجود دارد." });
            var actor = Actor(principal); if (actor is null) return Results.Unauthorized();
            if (row.Type != input.Type)
                return Results.Conflict(new {error = "نوع حساب قابل تغییر نیست. حساب جدیدی بسازید."});
            row.Name = input.Name!.Trim(); row.Type = input.Type!; row.Direction = input.Direction!;
            if (!ChannelGateway.Apply(row, input, app.Configuration)) return Results.BadRequest(new { error = "تنظیمات اتصال، جهت، ساعت و محدودیت‌ها را بررسی کنید." });
            row.Notes = input.Notes?.Trim() ?? ""; row.Revision++; row.UpdatedAt = DateTimeOffset.UtcNow;
            db.CommunicationChannelEvents.Add(new CommunicationChannelEvent { ChannelId = row.Id, Action = "Updated", ActorId = actor });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "کانال هم‌زمان تغییر کرده است." }); }
            return Results.Ok(row);
        }).RequireAuthorization(p => p.RequireRole(admins));

        api.MapGet("/messages", async (string? box, string? search, string? status, Guid? channelId, Guid? conversationOf, ClaimsPrincipal principal, int? page, int? pageSize, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1; var size = pageSize ?? 30;
            if (current is < 1 or > 1000000 || size is < 1 or > 100) return Results.BadRequest(new { error = "صفحه‌بندی معتبر نیست." });
            var query = db.CommunicationMessages.AsNoTracking();
            if (box == "conversations") query = query.Where(x => x.Direction == "Inbound" || x.ReplyToId != null);
            else if (box == "inbox") query = query.Where(x => x.Direction == "Inbound");
            else if (box == "drafts") query = query.Where(x => x.Status == "Draft");
            else if (box == "outbox") query = query.Where(x => x.Direction == "Outbound" && x.Status != "Draft");
            else if (!string.IsNullOrEmpty(box) && box != "all") return Results.BadRequest(new { error = "صندوق پیام معتبر نیست." });
            if ((search?.Length ?? 0) > 160 || (!string.IsNullOrEmpty(status) && !MessageStatuses.Contains(status)
                && status is not ("Sending" or "Unconfirmed" or "Delivered" or "Undeliverable"))) return Results.BadRequest();
            if (channelId.HasValue) query = query.Where(x => x.ChannelId == channelId);
            if (!string.IsNullOrEmpty(status)) query = query.Where(x => x.Status == status);
            if (conversationOf.HasValue)
            {
                var anchor = await db.CommunicationMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == conversationOf, ct);
                if (anchor == null) return Results.NotFound();
                query = query.Where(x => x.ChannelId == anchor.ChannelId && x.ThreadKey == anchor.ThreadKey);
                if (anchor.ThreadKey == null)
                {
                    if (anchor.ContactId.HasValue) query = query.Where(x => x.ContactId == anchor.ContactId);
                    else query = query.Where(x => x.Id == anchor.Id);
                }
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(x => x.Subject.Contains(term) || x.Content.Contains(term) || x.Sender.Contains(term)
                    || db.Contacts.Any(c => c.Id == x.ContactId && c.Name.Contains(term))
                    || db.CommunicationChannels.Any(c => c.Id == x.ChannelId && c.Name.Contains(term)));
            }
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Skip((current - 1) * size).Take(size)
                .Select(x => new { x.Id, x.ChannelId, channelName = x.ChannelId == null ? null : db.CommunicationChannels.Where(c => c.Id == x.ChannelId).Select(c => c.Name).FirstOrDefault(), x.ContactId, contactName = x.ContactId == null ? null : db.Contacts.Where(c => c.Id == x.ContactId).Select(c => c.Name).FirstOrDefault(), x.Direction, x.Status, x.Subject, x.Content, x.Sender, x.CreatedBy, x.CreatedAt, x.UpdatedAt, x.Revision, x.ReplyToId, x.ThreadKey, isExternal = x.ExternalId != null, canReply = x.ExternalId != null && x.ThreadKey != null && x.CreatedAt >= DateTimeOffset.UtcNow.AddHours(-24) && x.Direction == "Inbound" && x.Status != "Closed" && db.CommunicationChannels.Any(c => c.Id == x.ChannelId && c.Status == "Active" && c.Direction == "Both" && c.Type != "WebForm" && c.Type != "Manual") }).ToListAsync(ct);
            return Results.Ok(new { items, total, canEdit = editors.Any(principal.IsInRole), canNote = admins.Any(principal.IsInRole), page = current, pageSize = size });
        }).RequireAuthorization(p => p.RequireRole(staff));
        api.MapPost("/messages", async (MessageInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidMessage(input, creating: true)) return Results.BadRequest(new { error = "عنوان، متن، جهت یا وضعیت پیام معتبر نیست." });
            if (!await ValidReferences(input, db, ct)) return Results.BadRequest(new { error = "کانال یا مخاطب انتخاب‌شده وجود ندارد." });
            var actor = Actor(principal); if (actor is null) return Results.Unauthorized();
            var row = CreateMessage(input, actor); db.CommunicationMessages.Add(row);
            if (row.Status == "Sent") db.CommunicationReceipts.Add(new CommunicationReceipt { MessageId = row.Id, Kind = "Manual", Status = "ManuallyMarkedSent", Details = "ثبت دستی؛ تحویل ارائه‌دهنده تأیید نشده است.", ActorId = actor });
            await db.SaveChangesAsync(ct); return Results.Created($"/api/v1/communications/messages/{row.Id}", row);
        }).RequireAuthorization(p => p.RequireRole(editors));
        api.MapPut("/messages/{id:guid}", async (Guid id, MessageInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (!ValidMessage(input, creating: false) || input.Revision is null or < 1) return Results.BadRequest(new { error = "اطلاعات یا نسخه پیام معتبر نیست." });
            if (!await ValidReferences(input, db, ct)) return Results.BadRequest(new { error = "کانال یا مخاطب انتخاب‌شده وجود ندارد." });
            var row = await db.CommunicationMessages.SingleOrDefaultAsync(x => x.Id == id, ct); if (row is null) return Results.NotFound();
            if (row.Revision != input.Revision) return Results.Conflict(new { error = "پیام هم‌زمان تغییر کرده است؛ فهرست را تازه کنید." });
            var actor = Actor(principal); if (actor is null) return Results.Unauthorized();
            if (input.Direction != row.Direction || row.Status is "Closed" or "Sent")
                return Results.Conflict(new {error="جهت پیام یا پیام نهایی قابل تغییر نیست."});
            if (row.ExternalId != null)
            {
                if (row.Direction != "Inbound" || input.Status is not ("Read" or "Closed" or "Unread") || row.ChannelId != input.ChannelId || row.ContactId != input.ContactId || row.Subject != input.Subject || row.Content != input.Content || row.Sender != (input.Sender ?? ""))
                    return Results.Conflict(new { error = "تغییر این پیام مجاز نیست." });
                row.Status = input.Status; row.UpdatedAt = DateTimeOffset.UtcNow; row.Revision++;
                db.CommunicationReceipts.Add(new() { MessageId = id, Kind = "Workflow", Status = row.Status, ActorId = actor });
                try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
                return Results.Ok(new { row.Id, row.Status, row.Revision });
            }
            db.CommunicationReceipts.Add(new() { MessageId = id, Kind = "Workflow", Status = input.Status!, ActorId = actor });
            row.ChannelId = input.ChannelId; row.ContactId = input.ContactId; row.Direction = input.Direction!; row.Status = input.Status!; row.Subject = input.Subject!.Trim(); row.Content = input.Content!.Trim(); row.Sender = input.Sender?.Trim() ?? ""; row.Revision++; row.UpdatedAt = DateTimeOffset.UtcNow;
            if (row.Status == "Sent") db.CommunicationReceipts.Add(new CommunicationReceipt { MessageId = row.Id, Kind = "Manual", Status = "ManuallyMarkedSent", Details = "ثبت دستی؛ تحویل ارائه‌دهنده تأیید نشده است.", ActorId = actor });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "پیام هم‌زمان تغییر کرده است." }); }
            return Results.Ok(row);
        }).RequireAuthorization(p => p.RequireRole(editors));
        api.MapGet("/messages/{id:guid}/receipts", async (Guid id, EllamDbContext db, CancellationToken ct) => !await db.CommunicationMessages.AnyAsync(x => x.Id == id, ct) ? Results.NotFound() : Results.Ok(await db.CommunicationReceipts.AsNoTracking().Where(x => x.MessageId == id).OrderByDescending(x => x.OccurredAt).Select(x => new { x.Id, x.Kind, x.Status, x.Details, x.ActorId, x.OccurredAt }).ToListAsync(ct)))
            .RequireAuthorization(p => p.RequireRole(staff));
        api.MapPost("/messages/{id:guid}/receipts", async (Guid id, ReceiptInput input, ClaimsPrincipal principal, EllamDbContext db, CancellationToken ct) =>
        {
            if (input.Status != "ManualNote" || string.IsNullOrWhiteSpace(input.Details) || (input.Details?.Length ?? 0) > 1000) return Results.BadRequest(new { error = "وضعیت یا جزئیات رسید معتبر نیست." });
            var message = await db.CommunicationMessages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (message is null) return Results.NotFound();
            if (message.ExternalId != null) return Results.Conflict(new {error="ثبت دستی رسید روی پیام درگاه مجاز نیست."});
            var actor = Actor(principal); if (actor is null) return Results.Unauthorized();
            var row = new CommunicationReceipt { MessageId = id, Kind = "Manual", Status = "ManualNote", Details = input.Details?.Trim() ?? "", ActorId = actor };
            db.CommunicationReceipts.Add(row); await db.SaveChangesAsync(ct); return Results.Created($"/api/v1/communications/messages/{id}/receipts", new { row.Id, row.Kind, row.Status, row.Details, row.ActorId, row.OccurredAt });
        }).RequireAuthorization(p => p.RequireRole(admins));
    }

    private static string? Actor(ClaimsPrincipal p) => p.FindFirstValue(ClaimTypes.NameIdentifier);
    private static bool ValidChannel(ChannelInput i, bool creating) => !string.IsNullOrWhiteSpace(i.Name) && i.Name.Trim().Length <= 120 && i.Type is not null && ChannelTypes.Contains(i.Type) && i.Direction is not null && Directions.Contains(i.Direction) && i.Status is not null && ChannelStatuses.Contains(i.Status) && (i.Notes?.Length ?? 0) <= 1000 && (creating || i.Revision is > 0);
    private static bool ValidMessage(MessageInput i, bool creating) => i.Direction is not null && MessageDirections.Contains(i.Direction) && i.Status is not null && MessageStatuses.Contains(i.Status) && !string.IsNullOrWhiteSpace(i.Subject) && i.Subject.Trim().Length <= 200 && !string.IsNullOrWhiteSpace(i.Content) && i.Content.Trim().Length <= 10000 && (i.Sender?.Length ?? 0) <= 254 && (i.Direction == "Inbound" ? i.Status is "Read" or "Unread" or "Closed" : i.Status is "Draft" or "Sent" or "Failed" or "Closed") && (creating || i.Revision is > 0);
    private static async Task<bool> ValidReferences(MessageInput i, EllamDbContext db, CancellationToken ct) => (i.ChannelId is null || await db.CommunicationChannels.AnyAsync(x => x.Id == i.ChannelId && (x.Direction == i.Direction || x.Direction == "Both"), ct)) && (i.ContactId is null || await db.Contacts.AnyAsync(x => x.Id == i.ContactId, ct));
    private static CommunicationMessage CreateMessage(MessageInput i, string actor) => new() { ChannelId = i.ChannelId, ContactId = i.ContactId, Direction = i.Direction!, Status = i.Status!, Subject = i.Subject!.Trim(), Content = i.Content!.Trim(), Sender = i.Sender?.Trim() ?? "", CreatedBy = actor };
}
