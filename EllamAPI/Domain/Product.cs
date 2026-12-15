namespace Domain;

public enum ProductKind { Physical, Digital, Service }
public enum ProductPriceModel { Fixed, Negotiated }
// Keep existing persisted values stable: Draft=0 and Archived=1.
public enum ProductStatus { Draft = 0, Archived = 1, Review = 2, Active = 3 }

public sealed class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public ProductKind Kind { get; set; }
    public string Description { get; set; } = string.Empty;
    public string PricingRule { get; set; } = string.Empty;
    public decimal? PriceAmount { get; set; }
    public ProductPriceModel PriceModel { get; set; } = ProductPriceModel.Fixed;
    public string PriceUnit { get; set; } = "عدد";
    public string? CurrencyCode { get; set; } = "IRR";
    public decimal MinimumOrderQuantity { get; set; } = 1m;
    public DateOnly? PriceValidFrom { get; set; }
    public DateOnly? PriceValidTo { get; set; }
    public int? StockQuantity { get; set; }
    public ProductStatus Status { get; set; } = ProductStatus.Draft;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
