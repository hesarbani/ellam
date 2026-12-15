using System.Data;
using System.Text;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public sealed record DiscoveredCategorySegment(string Name, string? Url);

// Each source path has independent provenance; exact labels are shared only under the same parent.
public sealed class SourceCategoryImporter(EllamDbContext db)
{
    public async Task<Guid?> ImportPathAsync(Guid sourceId, string evidenceUrl, IReadOnlyList<DiscoveredCategorySegment> segments, CancellationToken ct)
    {
        if (segments.Count is < 1 or > 10 || !SafeUrl(evidenceUrl, out var evidence)) throw new ArgumentException("Invalid category evidence.");
        var ownsTransaction = db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        if (source is null || source.Status != SourceReviewStatus.Approved || !SafeUrl(source.BaseUrl, out var basis) || !InScope(evidence, basis)) throw new InvalidOperationException("Source is unavailable or out of scope.");
        var values = new List<(string Name, string? Url)>();
        foreach (var segment in segments)
        {
            var name = (segment.Name ?? "").Normalize(NormalizationForm.FormKC).Trim().Replace('ي', 'ی').Replace('ك', 'ک');
            if (name.Length is < 1 or > 150 || name.Any(char.IsControl)) throw new ArgumentException("Invalid category name.");
            string? url = null;
            if (!string.IsNullOrWhiteSpace(segment.Url)) { if (!SafeUrl(segment.Url, out var parsed) || !InScope(parsed, basis)) throw new ArgumentException("Invalid category URL."); url = new UriBuilder(parsed) { Fragment = "" }.Uri.AbsoluteUri; }
            values.Add((name, url));
        }
        var evidenceCanonical = new UriBuilder(evidence) { Fragment = "" }.Uri.AbsoluteUri;
        if (evidenceCanonical.Length > 1000) throw new ArgumentException("Invalid category evidence.");
        Guid? sourceParent = null, internalParent = null;
        foreach (var value in values)
        {
            var entry = await db.SourceCategories.SingleOrDefaultAsync(x => x.SourceId == sourceId && x.ParentId == sourceParent && x.Name == value.Name, ct);
            if (entry is null)
            {
                var category = await db.BusinessCategories.SingleOrDefaultAsync(x => x.ParentId == internalParent && x.Name == value.Name, ct);
                if (category is null) { category = new BusinessCategory { ParentId = internalParent, Name = value.Name }; db.BusinessCategories.Add(category); await db.SaveChangesAsync(ct); }
                entry = new SourceCategory { SourceId = sourceId, ParentId = sourceParent, CategoryId = category.Id, Name = value.Name, CategoryUrl = value.Url, EvidenceUrl = evidenceCanonical };
                db.SourceCategories.Add(entry);
            }
            else { entry.EvidenceUrl = evidenceCanonical; entry.ObservedAt = DateTimeOffset.UtcNow; if (value.Url is not null) entry.CategoryUrl = value.Url; }
            await db.SaveChangesAsync(ct);
            sourceParent = entry.Id; internalParent = entry.CategoryId;
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return internalParent;
    }

    private static bool SafeUrl(string value, out Uri uri)
    {
        uri = null!;
        return value.Length <= 1000 && Uri.TryCreate(value, UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);
    }
    private static bool InScope(Uri target, Uri basis)
    {
        if (!string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase)) return false;
        var path = target.AbsolutePath; var root = basis.AbsolutePath.TrimEnd('/');
        return !path.Contains("%2f", StringComparison.OrdinalIgnoreCase) && !path.Contains("%5c", StringComparison.OrdinalIgnoreCase) && !path.Contains("%25", StringComparison.OrdinalIgnoreCase) &&
               (root.Length == 0 || path == root || path.StartsWith(root + "/", StringComparison.Ordinal));
    }
}
