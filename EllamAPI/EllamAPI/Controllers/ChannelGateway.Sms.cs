using System.Data;
using System.Security.Claims;
using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static partial class ChannelGateway
{
    static Task<IResult> PrepareSms(Guid id, Outgoing input, EllamDbContext db, IConfiguration config, ClaimsPrincipal user, CancellationToken ct)
        => Dispatch(id, input, null, db, config, user, ct, prepareSms: true);

    static async Task<bool> CanText(EllamDbContext db, Outgoing input, string recipient, CancellationToken ct)
    {
        if (input.ContactId is not Guid contactId || string.IsNullOrWhiteSpace(input.Purpose) ||
            input.Purpose.Any(char.IsControl) || !SmsPolicy.ValidDestination(recipient)) return false;
        var phone = await db.Contacts.Where(c => c.Id == contactId).Select(c => c.BusinessPhone).SingleOrDefaultAsync(ct);
        if (!SmsPolicy.OwnsPhone(phone, recipient)) return false;
        var consent = await new ContactConsentEvaluator(db).Evaluate(contactId, PermissionChannel.Sms, input.Purpose, ct);
        if (consent != ConsentEvaluation.Allowed) return false;
        // Suppression follows the number even when another contact uses a different local spelling.
        await foreach (var blocked in db.Contacts.Where(c => c.DoNotContact).Select(c => c.BusinessPhone)
            .AsAsyncEnumerable().WithCancellation(ct))
            if (SmsPolicy.SamePhone(blocked, recipient)) return false;
        return true;
    }

    static async Task<IResult> StopSms(Guid id, Guid requestId, EllamDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor == null) return Results.Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var channel = await db.CommunicationChannels.FromSqlInterpolated(
            $"SELECT * FROM [CommunicationChannels] WITH (UPDLOCK,HOLDLOCK) WHERE Id = {id}").SingleOrDefaultAsync(ct);
        if (channel == null) return Results.NotFound();
        var key = "sms:" + requestId.ToString("N");
        var draft = await db.CommunicationMessages.SingleOrDefaultAsync(m => m.ChannelId == id &&
            m.ExternalId == key && m.CreatedBy == actor && m.Direction == "Outbound", ct);
        if (draft == null) return Results.Conflict(new { error = "درخواست در انتظار تأیید پیدا نشد. صندوق خروجی را بررسی کنید." });
        if (draft.Status == "Closed") return Results.Ok(new { draft.Id });
        if (draft.Status != "Draft") return Results.Conflict();
        draft.Status = "Closed";
        draft.Revision++;
        draft.UpdatedAt = DateTimeOffset.UtcNow;
        db.CommunicationReceipts.Add(new() { MessageId = draft.Id, ActorId = actor, Kind = "SmsConsent", Status = "Stopped" });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { draft.Id });
    }
}
