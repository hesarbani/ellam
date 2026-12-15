using System.Data;
using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastrcuture;

// Internal service only: callers must obtain evidence from the same authorized
// observation or a separately audited operator review, not from user free text.
// Identical phone numbers do not establish identity and never cause a merge.
public sealed class AdvertisementPartyLinker(EllamDbContext db)
{
    public async Task<AdvertisementPartyKind> LinkAsync(Guid advertisementId, AdvertisementPartyEvidence? evidence, CancellationToken ct)
    {
        var kind = AdvertisementPartyEvidencePolicy.Classify(evidence);
        var existingTransaction = db.Database.CurrentTransaction;
        if (existingTransaction is not null && existingTransaction.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Party linking requires a serializable transaction.");
        await using var tx = existingTransaction is null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        // Lock the advertisement before checking provenance to serialize duplicate calls.
        var ad = await db.SourceAdvertisements.FromSqlInterpolated($"SELECT * FROM [SourceAdvertisements] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={advertisementId}")
            .SingleOrDefaultAsync(ct);
        if (ad is null) return AdvertisementPartyKind.NeedsReview;
        if (kind == AdvertisementPartyKind.NeedsReview)
            return await RequireReview(advertisementId, "AMBIGUOUS_EVIDENCE", tx, ct);
        var existing = await db.Set<AdvertisementPartyLink>().SingleOrDefaultAsync(x => x.AdvertisementId == advertisementId, ct);
        if (evidence!.Field == "divar_pro_profile")
            return await LinkProAsync(ad, existing, evidence, tx, ct);
        if (existing is not null)
        {
            if (!(kind == AdvertisementPartyKind.Person && existing.ContactId is not null ||
                    kind == AdvertisementPartyKind.Business && existing.OrganizationId is not null))
                return await RequireReview(advertisementId, "CONFLICTING_EVIDENCE", tx, ct);
            await ResolveReview(advertisementId, ct);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return kind;
        }
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ad.SourceId, ct);
        var phones = await db.SourceAdvertisementPhones.AsNoTracking().Where(x => x.AdvertisementId == ad.Id).OrderBy(x => x.Number).Select(x => x.Number).ToArrayAsync(ct);
        if (source is not { Status: SourceReviewStatus.Approved }) return await RequireReview(advertisementId, "SOURCE_UNAVAILABLE", tx, ct);
        if (phones.Length == 0) return await RequireReview(advertisementId, "PHONE_UNAVAILABLE", tx, ct);
        // A shared or recycled phone is ambiguous, not proof that two ads
        // belong to the same party. Avoid both automatic merging and creating
        // a duplicate; an operator must review the candidate instead.
        if (await db.Contacts.AnyAsync(x => phones.Contains(x.BusinessPhone), ct) ||
            await db.Organizations.AnyAsync(x => phones.Contains(x.BusinessPhone), ct) ||
            await db.OrganizationPhones.AnyAsync(x => phones.Contains(x.Number), ct))
            return await RequireReview(advertisementId, "SHARED_PHONE", tx, ct);
        var link = new AdvertisementPartyLink { AdvertisementId = ad.Id, EvidenceValue = evidence!.Value.Trim() };
        if (kind == AdvertisementPartyKind.Person)
        {
            var contact = new Contact { Name = evidence.NameField == "advertiser_name" ? (evidence.NameValue ?? "").Trim() : "", BusinessPhone = phones[0] };
            if (contact.Name.Length > 150 || contact.Name.Any(char.IsControl)) return await RequireReview(advertisementId, "INVALID_NAME", tx, ct);
            db.Contacts.Add(contact); link.ContactId = contact.Id;
        }
        else
        {
            // An existing source URL may already identify an operator-curated
            // business. Do not silently attach it or overwrite manual data.
            if (await db.Organizations.AnyAsync(x => x.SourceId == ad.SourceId && x.SourceUrl == ad.Url && x.MergedIntoOrganizationId == null, ct))
                return await RequireReview(advertisementId, "EXISTING_SOURCE_URL", tx, ct);
            var business = new Organization { Name = evidence.NameValue!.Trim(), SourceId = ad.SourceId, SourceUrl = ad.Url,
                SourceObservedAt = ad.ObservedAt, BusinessPhone = phones[0] };
            db.Organizations.Add(business); link.OrganizationId = business.Id;
            foreach (var phone in phones)
                db.OrganizationPhones.Add(new OrganizationPhone { OrganizationId = business.Id, SourceId = ad.SourceId, SourceUrl = ad.Url, Number = phone });
        }
        db.Set<AdvertisementPartyLink>().Add(link);
        await ResolveReview(advertisementId, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return kind;
    }

    private async Task<AdvertisementPartyKind> LinkProAsync(SourceAdvertisement ad, AdvertisementPartyLink? existing,
        AdvertisementPartyEvidence evidence, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx, CancellationToken ct)
    {
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == ad.SourceId, ct);
        if (source is not { Status: SourceReviewStatus.Approved } || !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var sourceUri) ||
            sourceUri.Scheme != Uri.UriSchemeHttps || sourceUri.IdnHost != "divar.ir")
            return await RequireReview(ad.Id, "SOURCE_UNAVAILABLE", tx, ct);
        var phones = await db.SourceAdvertisementPhones.AsNoTracking().Where(x => x.AdvertisementId == ad.Id)
            .OrderBy(x => x.Number).Select(x => x.Number).ToArrayAsync(ct);
        if (phones.Length == 0) return await RequireReview(ad.Id, "PHONE_UNAVAILABLE", tx, ct);
        // Serialize observations for the same profile across separate workers.
        // Hashing keeps the lock resource bounded and avoids collation effects.
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(evidence.Value)));
        var resource = $"divar-pro:{ad.SourceId:N}:{digest}";
        await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @result int; EXEC @result = sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; IF @result < 0 THROW 51000, 'Unable to acquire Divar profile lock', 1;", ct);
        // SourceUrl is also protected by a persisted hash unique index.
            var business = await db.Organizations.SingleOrDefaultAsync(x => x.MergedIntoOrganizationId == null && x.SourceId == ad.SourceId &&
            EF.Functions.Collate(x.SourceUrl, "Latin1_General_100_BIN2") == evidence.Value, ct);
        if (existing is not null && (existing.OrganizationId is null || business is null || existing.OrganizationId != business.Id))
            return await RequireReview(ad.Id, "CONFLICTING_EVIDENCE", tx, ct);
        if (business is null)
        {
            if (await db.Contacts.AnyAsync(x => phones.Contains(x.BusinessPhone), ct) ||
                await db.Organizations.AnyAsync(x => phones.Contains(x.BusinessPhone), ct) ||
                await db.OrganizationPhones.AnyAsync(x => phones.Contains(x.Number), ct))
                return await RequireReview(ad.Id, "SHARED_PHONE", tx, ct);
            business = new Organization { Name = evidence.NameValue!.Trim(), SourceId = ad.SourceId,
                SourceUrl = evidence.Value, SourceObservedAt = ad.ObservedAt, BusinessPhone = phones[0] };
            if (ad.SourceCategoryId is { } sourceCategoryId)
            {
                var category = await db.SourceCategories.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceCategoryId && x.SourceId == ad.SourceId, ct);
                if (category is not null) { business.CategoryId = category.CategoryId; business.Category = category.Name; business.AutoCategorySourceId = category.Id; }
            }
            db.Organizations.Add(business);
        }
        // Missing or malformed new evidence must never erase existing data.
        if (string.IsNullOrEmpty(business.Address) && ValidText(evidence.Address, 1000)) business.Address = evidence.Address!.Trim();
        if (string.IsNullOrEmpty(business.City) && ValidText(evidence.City, 100)) business.City = evidence.City!.Trim();
        if (string.IsNullOrEmpty(business.Province) && ValidText(evidence.Province, 100)) business.Province = evidence.Province!.Trim();
        if (business.Latitude is null && business.Longitude is null && evidence.Latitude is { } lat && evidence.Longitude is { } lon &&
            double.IsFinite(lat) && double.IsFinite(lon) && lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
        { business.Latitude = lat; business.Longitude = lon; }
        foreach (var phone in phones)
        {
            if (!await db.OrganizationPhones.AnyAsync(x => x.OrganizationId == business.Id && x.Number == phone, ct))
                db.OrganizationPhones.Add(new OrganizationPhone { OrganizationId = business.Id, SourceId = ad.SourceId, SourceUrl = ad.Url, Number = phone });
        }
        if (existing is null)
            db.Set<AdvertisementPartyLink>().Add(new AdvertisementPartyLink { AdvertisementId = ad.Id, OrganizationId = business.Id, EvidenceValue = evidence.Value });
        await ResolveReview(ad.Id, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return AdvertisementPartyKind.Business;
    }

    private static bool ValidText(string? value, int maxLength) => !string.IsNullOrWhiteSpace(value) &&
        value.Trim().Length <= maxLength && !value.Any(char.IsControl);

    private async Task<AdvertisementPartyKind> RequireReview(Guid advertisementId, string reason,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx, CancellationToken ct)
    {
        var entry = await db.Set<AdvertisementPartyReview>().SingleOrDefaultAsync(x => x.AdvertisementId == advertisementId, ct);
        if (entry is null) { entry = new AdvertisementPartyReview { AdvertisementId = advertisementId }; db.Set<AdvertisementPartyReview>().Add(entry); }
        entry.Status = "Pending"; entry.Reason = reason; entry.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return AdvertisementPartyKind.NeedsReview;
    }

    private async Task ResolveReview(Guid advertisementId, CancellationToken ct)
    {
        var entry = await db.Set<AdvertisementPartyReview>().SingleOrDefaultAsync(x => x.AdvertisementId == advertisementId, ct);
        if (entry is not null) { entry.Status = "Resolved"; entry.UpdatedAt = DateTimeOffset.UtcNow; }
    }
}
