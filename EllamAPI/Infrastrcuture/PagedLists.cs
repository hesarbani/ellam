using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;

public sealed class PagedLists(EllamDbContext db) : IPagedLists
{
    public async Task<object?> Get(string resource, int page, int pageSize, string search, CancellationToken ct) => resource switch
    {
        "products" => await Page(db.Products.AsNoTracking().Where(x => x.Name.Contains(search) || x.Description.Contains(search)).OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "organizations" => await Organizations(page, pageSize, search, null, null, null, null, null, null, ct),
        "contacts" => await Page(db.Contacts.AsNoTracking().Where(x => x.Name.Contains(search) || x.Position.Contains(search) || x.BusinessPhone.Contains(search)).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "contacts-incomplete" => await Page(db.Contacts.AsNoTracking().Where(x => x.BusinessPhone.Trim() == "" && (x.Name.Contains(search) || x.Position.Contains(search) || x.BusinessPhone.Contains(search))).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "contacts-duplicate-phone" => await DuplicatePhones(page, pageSize, search, ct),
        "campaigns" => await Page(db.Campaigns.AsNoTracking().Where(x => x.Name.Contains(search) || x.Product.Contains(search)).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "campaign-reviews" => await Page(db.Campaigns.AsNoTracking().Where(x => x.Status == CampaignStatus.Review && (x.Name.Contains(search) || x.Product.Contains(search))).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "sources" => await Page(db.DiscoverySources.AsNoTracking().Where(x => x.Name.Contains(search) || x.BaseUrl.Contains(search)).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "source-reviews" => await Page(db.DiscoverySources.AsNoTracking().Where(x => x.Status == SourceReviewStatus.Pending && (x.Name.Contains(search) || x.BaseUrl.Contains(search))).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "opportunities" => await Page(db.Opportunities.AsNoTracking().Where(x => x.Title.Contains(search) || x.Evidence.Contains(search) || x.AssignedTo.Contains(search)).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        "tasks" => await Page(db.SalesTasks.AsNoTracking().Where(x => x.Title.Contains(search) || x.Assignee.Contains(search) || (x.Opportunity != null && x.Opportunity.Title.Contains(search))).OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id), page, pageSize, ct),
        _ => null
    };
    public async Task<object> Organizations(int page, int pageSize, string search, Guid? categoryId, Guid? sourceId, string? province, string? city, DateTimeOffset? from, DateTimeOffset? toExclusive, CancellationToken ct)
    {
        var query = db.Organizations.AsNoTracking().Where(x => x.MergedIntoOrganizationId == null && (x.Name.Contains(search) || x.Category.Contains(search) || x.City.Contains(search) || x.BusinessPhone.Contains(search) || db.BusinessCategories.Any(c => c.Id == x.CategoryId && c.Name.Contains(search))));
        if (categoryId is { } root)
        {
            var categories = await db.BusinessCategories.AsNoTracking().Select(x => new { x.Id, x.ParentId }).ToListAsync(ct);
            var selected = new HashSet<Guid> { root };
            var children = categories.ToLookup(x => x.ParentId);
            var pending = new Queue<Guid>(); pending.Enqueue(root);
            while (pending.TryDequeue(out var current))
                foreach (var child in children[current]) if (selected.Add(child.Id)) pending.Enqueue(child.Id);
            var ids = selected.ToArray();
            query = query.Where(x => x.CategoryId.HasValue && ids.Contains(x.CategoryId.Value));
        }
        if (sourceId is { } source) query = query.Where(x => x.SourceId == source);
        if (!string.IsNullOrWhiteSpace(province)) query = query.Where(x => x.Province != null && x.Province.Contains(province.Trim()));
        if (!string.IsNullOrWhiteSpace(city)) query = query.Where(x => x.City.Contains(city.Trim()));
        if (from is { } start) query = query.Where(x => x.CreatedAt >= start);
        if (toExclusive is { } end) query = query.Where(x => x.CreatedAt < end);
        return await Page(query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => new { x.Id, x.Name, x.Category, x.CategoryId, CategoryName = db.BusinessCategories.Where(c => c.Id == x.CategoryId).Select(c => c.Name).FirstOrDefault(), x.City, x.Province, x.BusinessPhone, x.SourceUrl, x.SourceId, x.SourceObservedAt, x.PartyType, x.Website, x.Email, x.Address, x.Latitude, x.Longitude, x.ImageUrl, x.Description, x.CreatedAt }), page, pageSize, ct);
    }
    private async Task<PageResult<Contact>> DuplicatePhones(int page, int size, string search, CancellationToken ct)
    {
        // Only compare stored, digit-only values. No inferred identity or telephone normalization.
        var eligible = db.Contacts.AsNoTracking().Where(x => x.BusinessPhone.Length >= 7 && x.BusinessPhone.Length <= 15 &&
            !EF.Functions.Like(EF.Functions.Collate(x.BusinessPhone, "Latin1_General_100_BIN2"), "%[^0-9]%"));
        var repeated = eligible.GroupBy(x => x.BusinessPhone).Where(group => group.Count() > 1).Select(group => group.Key);
        var matches = eligible.Where(x => repeated.Contains(x.BusinessPhone) &&
            (x.Name.Contains(search) || x.BusinessPhone.Contains(search)))
            .OrderBy(x => x.BusinessPhone).ThenBy(x => x.Id);
        return await Page(matches, page, size, ct);
    }
    private static async Task<PageResult<T>> Page<T>(IQueryable<T> query, int page, int size, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PageResult<T>(items, total, page, size);
    }
}
