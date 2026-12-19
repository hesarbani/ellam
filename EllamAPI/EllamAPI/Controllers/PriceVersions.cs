using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;

namespace EllamAPI;

public sealed record PriceTier(decimal From, decimal Amount);
public sealed record TierChange(DateTimeOffset ExpectedUpdatedAt, int Revision, PriceTier[] Tiers);
public sealed record PriceCalculation(int Revision, decimal? UnitPrice, decimal? Total, string? Reason, decimal? TierFrom = null);
public sealed record PriceVersion(Guid ProductId, int Revision, string ActorId, DateTimeOffset RecordedAt,
    ProductPriceModel PriceModel, decimal? PriceAmount, decimal MinimumOrderQuantity, string PriceUnit,
    string? CurrencyCode, DateOnly? PriceValidFrom, DateOnly? PriceValidTo, string PricingRule,
    [property: System.Text.Json.Serialization.JsonIgnore] string TiersJson)
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public PriceTier[] Tiers => JsonSerializer.Deserialize<PriceTier[]>(TiersJson)!;
    public bool Matches(Product p) => PriceModel == p.PriceModel && PriceAmount == p.PriceAmount &&
        MinimumOrderQuantity == p.MinimumOrderQuantity && PriceUnit == p.PriceUnit && CurrencyCode == p.CurrencyCode &&
        PriceValidFrom == p.PriceValidFrom && PriceValidTo == p.PriceValidTo && PricingRule == p.PricingRule;
}

public static class PriceVersions
{
    private static IQueryable<PriceVersion> History(EllamDbContext db, Guid id) =>
        db.Database.SqlQuery<PriceVersion>($"SELECT * FROM dbo.ProductPriceVersions WHERE ProductId={id}")
            .OrderByDescending(x => x.Revision);

    // Every threshold is inclusive. The next one implicitly closes the previous interval.
    public static bool ValidTiers(Product p, PriceTier[]? tiers)
    {
        if (tiers == null || tiers.Length > 50) return false;
        if (tiers.Length == 0) return true;
        if (p.PriceModel != ProductPriceModel.Fixed || p.PriceAmount is null || p.CurrencyCode is null) return false;
        decimal previous = p.MinimumOrderQuantity;
        foreach (var t in tiers)
        {
            if (t is null || t.From <= previous || t.From > 999999999999999.999m || decimal.Round(t.From, 3) != t.From ||
                t.Amount < 0 || t.Amount > 9999999999999999.99m || decimal.Round(t.Amount, 2) != t.Amount) return false;
            previous = t.From;
        }
        return true;
    }

    public static async Task<PriceCalculation> Calculate(EllamDbContext db, Product product, decimal quantity, DateOnly date, CancellationToken ct)
    {
        var version = await History(db, product.Id).FirstOrDefaultAsync(ct);
        if (version is null || !version.Matches(product))
            return new(0, null, null, "نسخهٔ نرخ تغییر کرده یا موجود نیست. اطلاعات محصول را بررسی کنید.");
        return Compute(version, quantity, date);
    }

    public static PriceCalculation Compute(PriceVersion v, decimal quantity, DateOnly date)
    {
        PriceCalculation Reject(string reason) => new(v.Revision, null, null, reason);
        if (quantity <= 0 || decimal.Round(quantity, 3) != quantity) return Reject("تعداد معتبر نیست.");
        if (date < v.PriceValidFrom || date > v.PriceValidTo) return Reject("قیمت در این تاریخ معتبر نیست.");
        if (quantity < v.MinimumOrderQuantity) return Reject("تعداد کمتر از حداقل سفارش است.");
        if (v.PriceModel == ProductPriceModel.Negotiated) return Reject("قیمت نیازمند توافق انسانی است.");
        if (v.CurrencyCode is null || v.PriceAmount is null) return Reject("مبلغ یا ارز هنوز تأیید نشده است.");
        var tier = v.Tiers.LastOrDefault(x => x.From <= quantity);
        var rate = tier?.Amount ?? v.PriceAmount.Value;
        try
        {
            var total = decimal.Round(rate * quantity, 2, MidpointRounding.AwayFromZero);
            if (total <= 9999999999999999.99m)
                return new(v.Revision, rate, total, null, tier?.From ?? v.MinimumOrderQuantity);
        }
        catch (OverflowException) { }
        return Reject("مبلغ کل از محدودهٔ مجاز خارج است.");
    }

    private static Task Append(EllamDbContext db, Guid id, int revision, string actor, PriceTier[] tiers, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(tiers);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ProductPriceVersions
                (ProductId, Revision, ActorId, PriceModel, PriceAmount, MinimumOrderQuantity,
                 PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, TiersJson)
            SELECT Id, {revision}, {actor}, PriceModel, PriceAmount, MinimumOrderQuantity,
                   PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, {json}
            FROM dbo.Products WHERE Id={id}
            """, ct);
    }

    public static async Task<IResult> Save(Guid? id, ProductInput input, CatalogCommands commands, EllamDbContext db,
        ClaimsPrincipal principal, CancellationToken ct)
    {
        var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
        if (CatalogCommands.Validate(input) is { } error) return Results.BadRequest(new { error });
        if (input.MinimumOrderQuantity > 999999999999999.999m)
            return Results.BadRequest(new { error = "حداقل سفارش از محدودهٔ مجاز خارج است." });
        if (id.HasValue && input.ExpectedUpdatedAt is null)
            return Results.BadRequest(new { error = "نسخه محصول برای ویرایش الزامی است." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var product = id.HasValue ? await commands.UpdateProduct(id.Value, input, ct) : await commands.CreateProduct(input, ct);
            if (product is null) return Conflict();
            var old = await History(db, product.Id).FirstOrDefaultAsync(ct);
            if (old is null || !old.Matches(product))
            {
                var tiers = old?.Tiers ?? [];
                if (tiers.Length > 0 && (old!.PriceUnit != product.PriceUnit || old.CurrencyCode != product.CurrencyCode ||
                    !ValidTiers(product, tiers)))
                    return Results.Conflict(new { error = "ابتدا پلکان‌های قبلی را در قواعد قیمت حذف کنید." });
                await Append(db, product.Id, (old?.Revision ?? 0) + 1, actor, tiers, ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(product);
        }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
    }

    private static IResult Conflict() => Results.Conflict(new { error = "نسخه یا وضعیت محصول تغییر کرده است. فهرست را تازه کنید." });

    public static void Map(RouteGroupBuilder products)
    {
        products.MapGet("/{id:guid}/price-history", async (Guid id, int? page, EllamDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var query = History(db, id);
            var items = await query.Skip((Math.Clamp(page ?? 1, 1, 1000000) - 1) * 10).Take(10).ToArrayAsync(ct);
            bool editor = principal.IsInRole(AppRoles.Owner) || principal.IsInRole(AppRoles.Admin);
            var showActor = editor || principal.IsInRole(AppRoles.Auditor);
            return Results.Ok(new { items = items.Select(v => v with { ActorId = showActor ? v.ActorId : "" }),
                total = await query.CountAsync(ct), editor });
        });

        products.MapPut("/{id:guid}/price-tiers", async (Guid id, TierChange input, EllamDbContext db, ClaimsPrincipal principal, CancellationToken ct) =>
        {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var p = await db.Products.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (p.Status is not (ProductStatus.Active or ProductStatus.Draft) || p.UpdatedAt != input.ExpectedUpdatedAt) return Conflict();
            var old = await History(db, id).FirstOrDefaultAsync(ct);
            if (old is null || !old.Matches(p) || input.Revision != old.Revision) return Conflict();
            if (!ValidTiers(p, input.Tiers))
                return Results.BadRequest(new { error = "حداکثر ۵۰ آستانهٔ صعودی بالاتر از حداقل سفارش با مبلغ نامنفی وارد کنید." });
            if (input.Tiers.SequenceEqual(old.Tiers)) return Results.NoContent();
            if (p.Status == ProductStatus.Active) p.Status = ProductStatus.Review;
            p.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            await Append(db, id, old.Revision + 1, actor, input.Tiers, ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
