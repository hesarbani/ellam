using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217140000_ContactChanges")]
public sealed class ContactChanges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.ContactChanges (
            Id bigint IDENTITY PRIMARY KEY,
            ContactId uniqueidentifier NOT NULL REFERENCES dbo.Contacts(Id) ON DELETE CASCADE,
            FieldName varchar(30) NOT NULL,
            NewValue nvarchar(200) NULL,
            ActorId nvarchar(450) NOT NULL,
            RecordedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET()
        );
        CREATE INDEX IX_ContactChanges_Contact ON dbo.ContactChanges(ContactId,Id DESC);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE dbo.ContactChanges");
}
