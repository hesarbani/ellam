using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

// Read with SqlQuery<T>. No tracked entities or model snapshot changes.
[DbContext(typeof(EllamDbContext))]
[Migration("20261217120000_SalesDocuments")]
public sealed class SalesDocuments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF OBJECT_ID(N'dbo.SalesLinks', N'U') IS NULL
        CREATE TABLE dbo.SalesLinks(
            OpportunityId uniqueidentifier PRIMARY KEY REFERENCES dbo.Opportunities(Id) ON DELETE CASCADE,
            ContactId uniqueidentifier NOT NULL REFERENCES dbo.Contacts(Id)
        );
        IF OBJECT_ID(N'dbo.SalesEvents', N'U') IS NULL
        CREATE TABLE dbo.SalesEvents(
            OpportunityId uniqueidentifier NOT NULL, Revision int NOT NULL,
            ActionName varchar(20) NOT NULL, StageName varchar(20) NOT NULL,
            ActorId nvarchar(450) NOT NULL, AssignedTo nvarchar(150) NOT NULL,
            OccurredAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
            PRIMARY KEY(OpportunityId,Revision)
        );
        IF OBJECT_ID(N'dbo.SalesQuotes', N'U') IS NULL
        CREATE TABLE dbo.SalesQuotes(
            OpportunityId uniqueidentifier NOT NULL REFERENCES dbo.Opportunities(Id),
            VersionNo int NOT NULL, Revision int NOT NULL, PriceRevision int NOT NULL,
            ProductId uniqueidentifier NOT NULL, ContactId uniqueidentifier NOT NULL,
            Quantity decimal(19,3) NOT NULL CHECK(Quantity>0), PriceUnit nvarchar(40) NOT NULL,
            UnitPrice decimal(18,2) NOT NULL CHECK(UnitPrice>=0),
            Total decimal(18,2) NOT NULL CHECK(Total>=0), CurrencyCode varchar(3) NOT NULL,
            Terms nvarchar(1000) NOT NULL, ValidUntil date NOT NULL,
            PRIMARY KEY(OpportunityId,VersionNo), UNIQUE(OpportunityId,Revision)
        );
        IF OBJECT_ID(N'dbo.SalesContracts', N'U') IS NULL
        CREATE TABLE dbo.SalesContracts(
            OpportunityId uniqueidentifier PRIMARY KEY, VersionNo int NOT NULL,
            ContractNumber nvarchar(80) NOT NULL UNIQUE, Revision int NOT NULL,
            FOREIGN KEY(OpportunityId,VersionNo) REFERENCES dbo.SalesQuotes(OpportunityId,VersionNo)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE dbo.SalesContracts, dbo.SalesQuotes, dbo.SalesEvents, dbo.SalesLinks;");
}
