using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EllamAPI;

public static partial class ChannelGateway
{
    internal static Task<CommunicationMessage?> LockedMessage(EllamDbContext db, Guid channelId, Guid messageId, CancellationToken ct) =>
        db.CommunicationMessages.FromSqlInterpolated(
            $"SELECT * FROM CommunicationMessages WITH (UPDLOCK,HOLDLOCK) WHERE ChannelId={channelId} AND Id={messageId}")
            .SingleOrDefaultAsync(ct);

    // One immutable terminal outcome per reserved message. A re-signed identical
    // callback is acknowledged without inserting another receipt.
    public static async Task<IResult> Delivery(Guid id, HttpRequest request, IConfiguration config, EllamDbContext db, CancellationToken ct)
    {
        var account = Account(config,id);
        var secret = account["DeliverySecret"];
        if (secret is not {Length: >= 32} || string.IsNullOrWhiteSpace(account["BridgeUrl"])) return Results.NotFound();
        var time = request.Headers["X-Ellam-Timestamp"].ToString();
        var signature = request.Headers["X-Ellam-Signature"].ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds < now-300 || seconds > now+300 || signature.Length != 64 || !signature.All(char.IsAsciiHexDigit))
            return Results.Unauthorized();
        if (!request.HasJsonContentType()) return Results.BadRequest();
        var body = new byte[4097];
        var length = 0;
        while (length < body.Length)
        {
            var n = await request.Body.ReadAsync(body.AsMemory(length),ct);
            if (n == 0) break;
            length += n;
        }
        if (length == body.Length) return Results.StatusCode(413);
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,Encoding.UTF8.GetBytes(secret));
        mac.AppendData(Encoding.UTF8.GetBytes($"delivery.{id:N}.{time}."));
        mac.AppendData(body,0,length);
        if (!CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(),Convert.FromHexString(signature)))
            return Results.Unauthorized();

        Guid requestId;
        string? status;
        try
        {
            using var json = JsonDocument.Parse(body.AsMemory(0,length));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("requestId",out var key) || key.ValueKind != JsonValueKind.String ||
                !key.TryGetGuid(out requestId) || !root.TryGetProperty("status",out var state) ||
                state.ValueKind != JsonValueKind.String) return Results.BadRequest();
            status = state.GetString();
            if (status is not ("Delivered" or "Undeliverable")) return Results.BadRequest();
        }
        catch (JsonException) { return Results.BadRequest(); }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var message = await LockedMessage(db,id,requestId,ct);
        if (message is not {Direction:"Outbound",ExternalId:not null} ||
            !await db.CommunicationReceipts.AnyAsync(r => r.MessageId == requestId && r.Kind == "BridgeDelivery" && r.Status == "Reserved",ct))
            return Results.NotFound();
        if (message.Status == status) return Results.NoContent();
        if (message.Status is not ("Sending" or "Sent" or "Unconfirmed")) return Results.Conflict();
        message.Status = status;
        message.UpdatedAt = DateTimeOffset.UtcNow;
        message.Revision++;
        db.CommunicationReceipts.Add(new() {MessageId=requestId, Kind="BridgeDelivery", Status=status, ActorId="gateway"});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
