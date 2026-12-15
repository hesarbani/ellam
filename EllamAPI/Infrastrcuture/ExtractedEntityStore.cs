using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

// Store only caller-supplied observations; never fetch or infer data here.
public sealed class ExtractedEntityStore(EllamDbContext db)
{
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public async Task<Guid> StoreAsync(ExtractedEntityInput input, CancellationToken ct = default)
    {
        if (!ExtractedEntityValidation.IsValid(input)) throw new ArgumentException("Invalid observation.", nameof(input));
        // A crawler already owns a serializable lease-fenced transaction. Reuse
        // it so the checkpoint and observations are committed or rolled back together.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var source = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == input.SourceId, ct);
        if (source is null || source.Status != SourceReviewStatus.Approved || source.Revision != input.SourceRevision ||
            !Uri.TryCreate(source.BaseUrl, UriKind.Absolute, out var basis) || !Uri.TryCreate(input.SourceUrl, UriKind.Absolute, out var target) ||
            target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || target.UserInfo.Length != 0 || !string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Source is not approved or URL is outside its scope.");
        var root = basis.AbsolutePath.TrimEnd('/'); var path = target.AbsolutePath;
        if (path.Contains("%2f", StringComparison.OrdinalIgnoreCase) || path.Contains("%5c", StringComparison.OrdinalIgnoreCase) || path.Contains("%25", StringComparison.OrdinalIgnoreCase) ||
            (root.Length > 0 && path != root && !path.StartsWith(root + "/", StringComparison.Ordinal))) throw new InvalidOperationException("URL is outside the approved source path.");
        var canonical = new UriBuilder(target) { Fragment = "" }.Uri.AbsoluteUri;
        if (canonical.Length > 1000) throw new ArgumentException("URL is too long.", nameof(input));
        var urlHash = Hash(canonical); var keyHash = Hash(input.SourceEntityKey);
        var entity = await db.Set<ExtractedEntity>().SingleOrDefaultAsync(x => x.SourceId == input.SourceId && x.SourceUrlHash == urlHash && x.EntityType == input.EntityType && x.SourceEntityKeyHash == keyHash, ct);
        var now = DateTimeOffset.UtcNow;
        if (entity is null) { entity = new ExtractedEntity { SourceId = input.SourceId, SourceUrl = canonical, SourceUrlHash = urlHash, SourceEntityKey = input.SourceEntityKey, SourceEntityKeyHash = keyHash, EntityType = input.EntityType, FirstObservedAt = now }; db.Set<ExtractedEntity>().Add(entity); }
        else if (entity.SourceUrl != canonical || entity.SourceEntityKey != input.SourceEntityKey) throw new InvalidOperationException("Entity key collision.");
        entity.LastObservedAt = now;
        var existing = await db.Set<ExtractedFieldObservation>().Where(x => x.EntityId == entity.Id).Select(x => new { x.FieldName, x.ValueHash }).ToListAsync(ct);
        var seen = existing.Select(x => (x.FieldName, x.ValueHash)).ToHashSet();
        foreach (var field in input.Fields)
        {
            var valueHash = Hash(JsonSerializer.Serialize(new { field.RawValue, field.NormalizedValue, field.Evidence, field.Method, field.Confidence }));
            if (!seen.Add((field.Name, valueHash))) continue;
            db.Set<ExtractedFieldObservation>().Add(new ExtractedFieldObservation { EntityId = entity.Id, FieldName = field.Name, ValueHash = valueHash, RawValue = field.RawValue, NormalizedValue = field.NormalizedValue, Evidence = field.Evidence, Method = field.Method, Confidence = field.Confidence, ObservedAt = now });
        }
        await db.SaveChangesAsync(ct); if (tx is not null) await tx.CommitAsync(ct);
        return entity.Id;
    }
}
