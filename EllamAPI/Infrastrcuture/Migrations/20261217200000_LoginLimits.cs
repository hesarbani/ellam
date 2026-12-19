using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217200000_LoginLimits")]
public sealed class LoginLimits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.LoginLimits(
            PeerHash binary(32) NOT NULL PRIMARY KEY,
            ResetAt datetimeoffset NOT NULL,
            Attempts tinyint NOT NULL CHECK(Attempts BETWEEN 1 AND 10)
        );
        CREATE INDEX IX_LoginLimits_ResetAt ON dbo.LoginLimits(ResetAt);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE dbo.LoginLimits;");
}
