using Application;
using Domain;
using Microsoft.EntityFrameworkCore;
namespace Infrastrcuture;

public sealed class CatalogRepository(EllamDbContext db) : ICatalogRepository
{
    public async Task<IReadOnlyList<Product>> ListProducts(CancellationToken ct) => await db.Products.AsNoTracking().OrderByDescending(x => x.UpdatedAt).Take(100).ToListAsync(ct);
    public Task<Product?> FindProduct(Guid id, CancellationToken ct) => db.Products.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task AddProduct(Product item, CancellationToken ct) { db.Products.Add(item); await db.SaveChangesAsync(ct); }
    public async Task<IReadOnlyList<Organization>> ListOrganizations(CancellationToken ct) => await db.Organizations.AsNoTracking().Where(x => x.MergedIntoOrganizationId == null).OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    public Task<Organization?> FindOrganization(Guid id, CancellationToken ct) => db.Organizations.FirstOrDefaultAsync(x => x.Id == id && x.MergedIntoOrganizationId == null, ct);
    public async Task AddOrganization(Organization item, CancellationToken ct) { db.Organizations.Add(item); await db.SaveChangesAsync(ct); }
    public Task<bool> CategoryExists(Guid id, CancellationToken ct) => db.BusinessCategories.AnyAsync(x => x.Id == id, ct);
    public async Task Save(CancellationToken ct) => await db.SaveChangesAsync(ct);
    public async Task<bool> DeleteProductIfUnreferenced(Guid id, CancellationToken ct)
    {
        try { return await db.Products.Where(x => x.Id == id && x.Status == ProductStatus.Draft && !db.Opportunities.Any(o => o.ProductId == x.Id)).ExecuteDeleteAsync(ct) == 1; }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 547) { return false; }
        catch (DbUpdateException ex) when (ex.GetBaseException() is Microsoft.Data.SqlClient.SqlException { Number: 547 }) { return false; }
    }
    public async Task<bool> DeleteOrganizationIfUnreferenced(Guid id, CancellationToken ct)
    {
        try { return await db.Organizations.Where(x => x.Id == id && x.MergedIntoOrganizationId == null && !db.Contacts.Any(c => c.OrganizationId == x.Id) && !db.Opportunities.Any(o => o.OrganizationId == x.Id)).ExecuteDeleteAsync(ct) == 1; }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 547) { return false; }
        catch (DbUpdateException ex) when (ex.GetBaseException() is Microsoft.Data.SqlClient.SqlException { Number: 547 }) { return false; }
    }
}
