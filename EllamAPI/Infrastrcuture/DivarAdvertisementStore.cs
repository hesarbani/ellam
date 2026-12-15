using System.Data;
using System.Text.Json;
using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastrcuture;

// Invoke only after a bounded, authorized browser observation. This service
// never performs a network request or interprets an error as chat-only.
public sealed class DivarAdvertisementStore(EllamDbContext db)
{
    public async Task<DivarAdvertisementResult> SaveAsync(DivarAdvertisementObservation value, CancellationToken ct)
    {
        if (value.ContactState == "chat_only") return new(DivarAdvertisementDisposition.ChatOnly);
        if (value.ContactState != "phone") return new(DivarAdvertisementDisposition.Unavailable);
        if (!DivarAdvertisementValidation.TryNormalize(value, out var externalId, out var phones)) return new(DivarAdvertisementDisposition.Invalid);
        var categoryJson = JsonSerializer.Serialize(value.CategoryPath);
        if (categoryJson.Length > 4000) return new(DivarAdvertisementDisposition.Invalid);
        // A worker must own the outer serializable transaction so its lease
        // fence, page checkpoint and advertisement commit atomically.
        var current = db.Database.CurrentTransaction;
        if (current is not null && current.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("An existing advertisement transaction must be serializable.");
        await using var tx = current is null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == value.SourceId, ct);
        var access = await db.SourceAccessSettings.SingleOrDefaultAsync(x => x.SourceId == value.SourceId, ct);
        if (source is null || source.Status != SourceReviewStatus.Approved || source.Revision != value.SourceRevision ||
            !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var sourceUri) || sourceUri.Scheme != Uri.UriSchemeHttps ||
            sourceUri.IdnHost != "divar.ir" || sourceUri.AbsolutePath.Trim('/') != "" ||
            access is null || access.Mode != "BrowserSession" || access.Revision != value.AccessRevision)
            return new(DivarAdvertisementDisposition.SourceChanged);
        var ad = await db.SourceAdvertisements.Include(x => x.Phones).SingleOrDefaultAsync(x => x.SourceId == value.SourceId && x.ExternalId == externalId, ct);
        if (ad is null) { ad = new SourceAdvertisement { SourceId = value.SourceId, ExternalId = externalId }; db.SourceAdvertisements.Add(ad); }
        ad.Url = value.Url; ad.Title = value.Title.Trim(); ad.Description = value.Description;
        ad.ObservedAt = DateTimeOffset.UtcNow;
        if (value.CategoryPath.Count > 0)
        {
            var categoryId = await new SourceCategoryImporter(db).ImportPathAsync(value.SourceId, value.Url,
                value.CategoryPath.Select(x => new DiscoveredCategorySegment(x.Name, x.Url)).ToArray(), ct);
            ad.SourceCategoryId = await db.SourceCategories.Where(x => x.SourceId == value.SourceId && x.CategoryId == categoryId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
            ad.CategoryPathJson = categoryJson;
        }
        foreach (var phone in phones)
            if (!ad.Phones.Any(x => x.Number == phone))
            {
                var entry = new SourceAdvertisementPhone { AdvertisementId = ad.Id, Number = phone };
                db.SourceAdvertisementPhones.Add(entry);
                ad.Phones.Add(entry);
            }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new(DivarAdvertisementDisposition.Saved, ad.Id);
    }
}
