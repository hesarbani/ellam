using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;

var day = new DateOnly(2026, 12, 17);
var p = new Product { PriceAmount = 10.01m, MinimumOrderQuantity = 2m, CurrencyCode = "IRT" };
PriceTier[] tiers = [new(10, 9.99m), new(100, 8.5m)];
var v = new PriceVersion(p.Id, 3, "test", DateTimeOffset.UtcNow, ProductPriceModel.Fixed,
    p.PriceAmount, 2, "unit", "IRT", day, day, "", JsonSerializer.Serialize(tiers));
void Check(bool ok, string name) { if (!ok) throw new Exception(name); }
Check(PriceVersions.ValidTiers(p, tiers), "tiers");
Check(!PriceVersions.ValidTiers(p, [new(2m, 1)]), "duplicate base");
Check(!PriceVersions.ValidTiers(p, [new(10, 1),new(10, 2)]), "overlap");
Check(!PriceVersions.ValidTiers(p, [new(10, 1.001m)]), "precision");
Check(!PriceVersions.ValidTiers(p, [new(10, -1)]), "negative");
Check(PriceVersions.Compute(v, 1.999m, day).Total == null, "below minimum");
Check(PriceVersions.Compute(v, 2.5m, day).Total == 25.03m, "round midpoint");
Check(PriceVersions.Compute(v, 9.999m, day).UnitPrice == 10.01m, "prior");
Check(PriceVersions.Compute(v, 10, day).Total == 99.90m, "threshold");
Check(PriceVersions.Compute(v, 100, day).Total == 850, "last tier");
Check(PriceVersions.Compute(v, 10, day.AddDays(1)).Total == null, "expired");
Check(PriceVersions.Compute(v, 10, day.AddDays(-1)).Total == null, "future");
Check(PriceVersions.Compute(v, decimal.MaxValue, day).Total == null, "overflow");
Check(PriceVersions.Compute(v with { PriceModel = ProductPriceModel.Negotiated }, 10, day).Total == null, "negotiated");
Check(PriceVersions.Compute(v with { CurrencyCode = null }, 10, day).Total == null, "legacy currency");
Check(PriceVersions.Compute(v with { PriceAmount = 0 }, 2, day).Total == 0, "zero");
using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>()
    .UseSqlServer("Server=localhost;Database=OfflineOnly;Trusted_Connection=True").Options);
var sql = db.Database.SqlQuery<PriceVersion>($"SELECT * FROM dbo.ProductPriceVersions WHERE ProductId={p.Id}")
    .OrderByDescending(x => x.Revision).Take(10).ToQueryString();
Check(sql.Contains("ORDER BY"), "history translation");
Check(db.Database.GetMigrations().Contains("20261217110000_ProductPriceVersions"), "migration discovery");
var script = db.GetService<IMigrator>().GenerateScript("20261217093956_CommunicationGateways",
    "20261217110000_ProductPriceVersions", MigrationsSqlGenerationOptions.Idempotent);
Check(script.Contains("INSERT dbo.ProductPriceVersions") && script.Contains("ProtectProductPriceVersions"), "migration SQL generation");
Console.WriteLine("Price checks passed.");
