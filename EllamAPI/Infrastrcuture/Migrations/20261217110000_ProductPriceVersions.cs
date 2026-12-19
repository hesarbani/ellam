using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217110000_ProductPriceVersions")]
public sealed class ProductPriceVersions : Migration
{
    protected override void Up(MigrationBuilder builder)
    {
        // No cascading FK. Retain the audit trail even for removed drafts.
        builder.Sql("""
            IF OBJECT_ID('dbo.ProductPriceVersions', 'U') IS NULL
            BEGIN
                CREATE TABLE dbo.ProductPriceVersions (
                    ProductId uniqueidentifier NOT NULL,
                    Revision int NOT NULL,
                    ActorId nvarchar(450) NOT NULL,
                    RecordedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
                    PriceModel int NOT NULL,
                    PriceAmount decimal(18,2) NULL,
                    MinimumOrderQuantity decimal(18,3) NOT NULL,
                    PriceUnit nvarchar(40) NOT NULL,
                    CurrencyCode nvarchar(3) NULL,
                    PriceValidFrom date NULL,
                    PriceValidTo date NULL,
                    PricingRule nvarchar(300) NOT NULL,
                    TiersJson nvarchar(max) NOT NULL CHECK (ISJSON(TiersJson)=1),
                    PRIMARY KEY (ProductId, Revision)
                );
                INSERT dbo.ProductPriceVersions
                    (ProductId, Revision, ActorId, PriceModel, PriceAmount, MinimumOrderQuantity,
                     PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, TiersJson)
                SELECT Id, 1, 'migration', PriceModel, PriceAmount, MinimumOrderQuantity,
                       PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, '[]'
                FROM dbo.Products;
            END
            """);
        builder.Sql("""
            EXEC(N'CREATE OR ALTER TRIGGER dbo.ProtectProductPriceVersions
            ON dbo.ProductPriceVersions INSTEAD OF UPDATE, DELETE
            AS BEGIN
                THROW 51000, ''Product price history is immutable.'', 1;
            END');
            """);
    }

    protected override void Down(MigrationBuilder builder) =>
        throw new NotSupportedException("Archive price history before reverting this migration.");
}
