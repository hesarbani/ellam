using System.Data;
using Application;
using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class OrganizationRefreshEndpoint
{
    public static async Task<IResult> Handle(Guid id, EllamDbContext db, IDiscoveryPreview preview, CancellationToken ct)
    {
        var initial = await db.Organizations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (initial is null || initial.MergedIntoOrganizationId is not null) return Results.NotFound();
        if (initial.SourceId is null) return Results.Conflict(new { error = "برای این کسب‌وکار منبعی ثبت نشده است." });
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == initial.SourceId, ct);
        if (source is null || source.Status != SourceReviewStatus.Approved || !CrawlHandler.TryCanonical(initial.SourceUrl, source.BaseUrl, out var target) || target != initial.SourceUrl)
            return Results.Conflict(new { error = "منبع تأیید نشده یا نشانی کسب‌وکار خارج از محدوده منبع است." });
        if (!await SourceAccessGuard.IsPublic(db, source.Id, ct)) return SourceAccessGuard.NotReady();
        PreviewObservation observation;
        try { observation = await preview.Fetch(target, new Uri(source.BaseUrl).IdnHost, ct); }
        catch (DiscoveryPreviewException ex) { return Results.UnprocessableEntity(new { error = ex.Message }); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return Results.Problem("دریافت صفحه فعلاً ممکن نیست؛ بعداً دوباره تلاش کنید.", statusCode: 503); }
        if (!observation.IsBusinessDetail || observation.SourceUrl != target)
            return Results.UnprocessableEntity(new { error = "اطلاعات این صفحه به عنوان جزئیات کسب‌وکار شناسایی نشد." });

        // Do not hold SQL locks while performing network I/O. Recheck identity and
        // source approval inside a serializable transaction immediately before saving.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var currentSource = await db.DiscoverySources.SingleOrDefaultAsync(x => x.Id == source.Id, ct);
        var current = await db.Organizations.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (!await SourceAccessGuard.IsPublic(db, source.Id, ct)) return SourceAccessGuard.NotReady();
        if (currentSource is null || currentSource.Status != SourceReviewStatus.Approved || currentSource.Revision != source.Revision || current is null || current.MergedIntoOrganizationId is not null || current.SourceId != source.Id || current.SourceUrl != target)
            return Results.Conflict(new { error = "منبع یا کسب‌وکار هنگام دریافت تغییر کرده است؛ دوباره تلاش کنید." });
        Guid? categoryId = null, categorySourceId = null;
        if (observation.CategoryPaths is { Length: 1 } && string.IsNullOrWhiteSpace(current.Category) && current.CategoryId is null)
        {
            try
            {
                var path = observation.CategoryPaths[0];
                categoryId = await new SourceCategoryImporter(db).ImportPathAsync(source.Id, target, path.Select(x => new DiscoveredCategorySegment(x.Name, x.Url)).ToArray(), ct);
                if (categoryId is Guid resolved)
                {
                    var label = await db.BusinessCategories.AsNoTracking().Where(x => x.Id == resolved).Select(x => x.Name).SingleOrDefaultAsync(ct);
                    if (label is null || !string.IsNullOrWhiteSpace(observation.Category) && !string.Equals(observation.Category.Trim(), label, StringComparison.Ordinal)) { categoryId = null; observation = observation with { Category = null }; }
                    else
                    {
                        var matches = await db.SourceCategories.AsNoTracking().Where(x => x.SourceId == source.Id && x.CategoryId == resolved).Select(x => x.Id).Take(2).ToArrayAsync(ct);
                        if (matches.Length != 1) { categoryId = null; observation = observation with { Category = null }; }
                        else { categorySourceId = matches[0]; observation = observation with { Category = label }; }
                    }
                }
            }
            catch (ArgumentException) { categoryId = null; }
        }
        var categoryWasMissing = current.CategoryId is null && string.IsNullOrWhiteSpace(current.Category);
        DiscoveryOrganizationEnrichment.FillMissing(current, observation, categoryId);
        if (categoryWasMissing && categoryId is not null && categorySourceId is not null && current.CategoryId == categoryId)
            current.AutoCategorySourceId = categorySourceId;
        await OrganizationPhoneObservations.Record(db, current, observation.Phones, source.Id, target, ct);
        current.SourceObservedAt = DateTimeOffset.UtcNow;
        if (current.Revision == int.MaxValue) return Results.Conflict(new { error = "نسخه کسب‌وکار قابل افزایش نیست." });
        current.Revision++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(current);
    }
}
