using Domain;
namespace Application;

public sealed record ProductInput(string Name, ProductKind Kind, string? Description, string? PricingRule, decimal? PriceAmount = null, int? StockQuantity = null, DateTimeOffset? ExpectedUpdatedAt = null, ProductPriceModel PriceModel = ProductPriceModel.Fixed, string? PriceUnit = "عدد", string? CurrencyCode = "IRR", decimal MinimumOrderQuantity = 1m, DateOnly? PriceValidFrom = null, DateOnly? PriceValidTo = null);
public sealed record ProductStatusChange(string Action, DateTimeOffset ExpectedUpdatedAt);
public sealed record OrganizationInput(string Name, string? Category, string? City, string? BusinessPhone, string? SourceUrl, Guid? CategoryId = null, string? PartyType = null, string? Website = null, string? Email = null, string? Address = null, double? Latitude = null, double? Longitude = null, string? ImageUrl = null, string? Description = null, string? Province = null);

public interface ICatalogRepository
{
    Task<IReadOnlyList<Product>> ListProducts(CancellationToken ct);
    Task<Product?> FindProduct(Guid id, CancellationToken ct);
    Task AddProduct(Product item, CancellationToken ct);
    Task<IReadOnlyList<Organization>> ListOrganizations(CancellationToken ct);
    Task<Organization?> FindOrganization(Guid id, CancellationToken ct);
    Task AddOrganization(Organization item, CancellationToken ct);
    Task<bool> CategoryExists(Guid id, CancellationToken ct);
    Task Save(CancellationToken ct);
    Task<bool> DeleteProductIfUnreferenced(Guid id, CancellationToken ct);
    Task<bool> DeleteOrganizationIfUnreferenced(Guid id, CancellationToken ct);
}

public sealed class CatalogQueries(ICatalogRepository repository)
{
    public Task<IReadOnlyList<Product>> Products(CancellationToken ct) => repository.ListProducts(ct);
    public Task<Product?> Product(Guid id, CancellationToken ct) => repository.FindProduct(id, ct);
    public Task<IReadOnlyList<Organization>> Organizations(CancellationToken ct) => repository.ListOrganizations(ct);
    public Task<Organization?> Organization(Guid id, CancellationToken ct) => repository.FindOrganization(id, ct);
}

public sealed class CatalogCommands(ICatalogRepository repository)
{
    public static string? Validate(ProductInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150) return "نام محصول الزامی و حداکثر ۱۵۰ نویسه است.";
        if (!Enum.IsDefined(input.Kind) || !Enum.IsDefined(input.PriceModel)) return "نوع محصول یا مدل قیمت معتبر نیست.";
        if ((input.Description?.Length ?? 0) > 2000 || (input.PricingRule?.Length ?? 0) > 300) return "طول اطلاعات محصول بیش از حد مجاز است.";
        if (input.PriceAmount is < 0 or > 9999999999999999.99m || (input.PriceAmount.HasValue && decimal.Round(input.PriceAmount.Value, 2) != input.PriceAmount.Value)) return "قیمت باید نامنفی و حداکثر دارای دو رقم اعشار باشد.";
        if (input.StockQuantity is < 0) return "موجودی نمی‌تواند منفی باشد.";
        if (string.IsNullOrWhiteSpace(input.PriceUnit) || input.PriceUnit.Trim().Length > 40) return "واحد قیمت الزامی و حداکثر ۴۰ نویسه است.";
        if (input.CurrencyCode is not null and not "IRR" and not "IRT") return "ارز فقط می‌تواند ریال (IRR) یا تومان (IRT) باشد.";
        if (input.MinimumOrderQuantity <= 0 || input.MinimumOrderQuantity > 9999999999999999.99m || decimal.Round(input.MinimumOrderQuantity, 3) != input.MinimumOrderQuantity) return "حداقل سفارش باید مثبت و حداکثر سه رقم اعشار داشته باشد.";
        if (input.PriceValidFrom.HasValue && input.PriceValidTo.HasValue && input.PriceValidTo < input.PriceValidFrom) return "پایان اعتبار نمی‌تواند پیش از شروع آن باشد.";
        if (input.PriceModel == ProductPriceModel.Fixed && !input.PriceAmount.HasValue) return "برای قیمت ثابت، مبلغ الزامی است.";
        if (input.PriceModel == ProductPriceModel.Fixed && input.CurrencyCode is null) return "برای قیمت ثابت، ارز مشخص را انتخاب کنید.";
        if (input.PriceModel == ProductPriceModel.Negotiated && input.PriceAmount.HasValue) return "برای قیمت توافقی، مبلغ ثابت وارد نکنید.";
        return null;
    }
    public static string? Validate(OrganizationInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150) return "نام کسب‌وکار الزامی و حداکثر ۱۵۰ نویسه است.";
        if ((input.Province?.Length ?? 0) > 100) return "نام استان حداکثر ۱۰۰ نویسه است.";
        if ((input.Category?.Length ?? 0) > 150 || (input.City?.Length ?? 0) > 100 || (input.BusinessPhone?.Length ?? 0) > 50 || (input.SourceUrl?.Length ?? 0) > 1000 || (input.Website?.Length ?? 0) > 1000 || (input.Email?.Length ?? 0) > 254 || (input.Address?.Length ?? 0) > 1000 || (input.ImageUrl?.Length ?? 0) > 1000 || (input.Description?.Length ?? 0) > 2000) return "طول اطلاعات کسب‌وکار بیش از حد مجاز است.";
        if (!ValidWebUrl(input.SourceUrl) || !ValidWebUrl(input.Website) || !ValidWebUrl(input.ImageUrl)) return "نشانی‌ها باید HTTP یا HTTPS معتبر باشند.";
        if (input.PartyType is not null and not "" and not "Natural" and not "Legal") return "نوع شخص معتبر نیست.";
        if (input.Latitude is < -90 or > 90 || input.Longitude is < -180 or > 180 || input.Latitude.HasValue != input.Longitude.HasValue || (input.Latitude.HasValue && (double.IsNaN(input.Latitude.Value) || double.IsNaN(input.Longitude!.Value)))) return "مختصات جغرافیایی معتبر نیست.";
        if (!string.IsNullOrWhiteSpace(input.Email) && (!System.Net.Mail.MailAddress.TryCreate(input.Email, out var email) || email.Address != input.Email.Trim())) return "نشانی ایمیل معتبر نیست.";
        return null;
    }
    private static bool ValidWebUrl(string? value) => string.IsNullOrWhiteSpace(value) || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && string.IsNullOrEmpty(uri.UserInfo));
    public Task<bool> CategoryExists(Guid id, CancellationToken ct) => repository.CategoryExists(id, ct);
    public async Task<Product> CreateProduct(ProductInput input, CancellationToken ct) { var item = new Product(); Apply(item, input); await repository.AddProduct(item, ct); return item; }
    public async Task<Product?> UpdateProduct(Guid id, ProductInput input, CancellationToken ct) { var item = await repository.FindProduct(id, ct); if (item is null || item.Status is not (ProductStatus.Draft or ProductStatus.Active) || input.ExpectedUpdatedAt is null || item.UpdatedAt != input.ExpectedUpdatedAt) return null; var wasActive = item.Status == ProductStatus.Active; Apply(item, input); if (wasActive) item.Status = ProductStatus.Review; await repository.Save(ct); return item; }
    public Task<bool> DeleteProduct(Guid id, CancellationToken ct) => repository.DeleteProductIfUnreferenced(id, ct);
    public async Task<Product?> ChangeProductStatus(Guid id, ProductStatusChange change, CancellationToken ct)
    {
        var item = await repository.FindProduct(id, ct);
        if (item is null || item.UpdatedAt != change.ExpectedUpdatedAt) return null;
        var next = (item.Status, change.Action) switch
        {
            (ProductStatus.Draft, "submit") => ProductStatus.Review,
            (ProductStatus.Review, "publish") => ProductStatus.Active,
            (ProductStatus.Review, "return") => ProductStatus.Draft,
            (ProductStatus.Active, "archive") => ProductStatus.Archived,
            (ProductStatus.Archived, "restore") => ProductStatus.Draft,
            _ => (ProductStatus?)null
        };
        if (next is null) return null;
        item.Status = next.Value;
        item.UpdatedAt = DateTimeOffset.UtcNow;
        await repository.Save(ct);
        return item;
    }
    public async Task<Organization> CreateOrganization(OrganizationInput input, CancellationToken ct) { var item = new Organization(); Apply(item, input); await repository.AddOrganization(item, ct); return item; }
    public async Task<Organization?> UpdateOrganization(Guid id, OrganizationInput input, CancellationToken ct) { var item = await repository.FindOrganization(id, ct); if (item is null || item.MergedIntoOrganizationId is not null) return null; if (!string.Equals(item.SourceUrl, input.SourceUrl?.Trim() ?? "", StringComparison.Ordinal)) { item.SourceId = null; item.SourceObservedAt = null; } Apply(item, input); if (item.Revision == int.MaxValue) return null; item.Revision++; await repository.Save(ct); return item; }
    public Task<bool> DeleteOrganization(Guid id, CancellationToken ct) => repository.DeleteOrganizationIfUnreferenced(id, ct);
    private static void Apply(Product item, ProductInput input) { item.Name = input.Name.Trim(); item.Kind = input.Kind; item.Description = input.Description?.Trim() ?? ""; item.PricingRule = input.PricingRule?.Trim() ?? ""; item.PriceModel = input.PriceModel; item.PriceAmount = input.PriceAmount; item.PriceUnit = input.PriceUnit!.Trim(); item.CurrencyCode = input.CurrencyCode; item.MinimumOrderQuantity = input.MinimumOrderQuantity; item.PriceValidFrom = input.PriceValidFrom; item.PriceValidTo = input.PriceValidTo; item.StockQuantity = input.StockQuantity; item.UpdatedAt = DateTimeOffset.UtcNow; }
    private static void Apply(Organization item, OrganizationInput input) { item.Name = input.Name.Trim(); item.Category = input.Category?.Trim() ?? ""; item.AutoCategorySourceId = null; item.City = input.City?.Trim() ?? ""; if (input.Province is not null) item.Province = input.Province.Trim(); item.BusinessPhone = input.BusinessPhone?.Trim() ?? ""; item.SourceUrl = input.SourceUrl?.Trim() ?? ""; item.CategoryId = input.CategoryId; item.PartyType = input.PartyType; item.Website = input.Website?.Trim(); item.Email = input.Email?.Trim(); item.Address = input.Address?.Trim(); item.Latitude = input.Latitude; item.Longitude = input.Longitude; item.ImageUrl = input.ImageUrl?.Trim(); item.Description = input.Description?.Trim(); }
}
