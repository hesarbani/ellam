using System.Data;
using Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastrcuture;

// The evidence must come from the verified output of this same preview, not
// from client input. Save and party linking are committed as one operation.
public sealed class DivarPreviewImporter(EllamDbContext db)
{
    public async Task<(DivarAdvertisementResult Advertisement, AdvertisementPartyKind? Party)> ImportAsync(
        DivarAdvertisementObservation observation, AdvertisementPartyEvidence? evidence, CancellationToken ct)
    {
        var current = db.Database.CurrentTransaction;
        if (current is not null && current.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Advertisement import requires a serializable transaction.");
        await using var tx = current is null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var saved = await new DivarAdvertisementStore(db).SaveAsync(observation, ct);
        AdvertisementPartyKind? party = null;
        if (saved.Disposition == DivarAdvertisementDisposition.Saved && saved.AdvertisementId is { } id)
            party = await new AdvertisementPartyLinker(db).LinkAsync(id, evidence, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return (saved, party);
    }
}
