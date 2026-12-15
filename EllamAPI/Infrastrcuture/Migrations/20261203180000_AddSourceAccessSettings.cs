using Infrastrcuture;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261203180000_AddSourceAccessSettings")]
public sealed class AddSourceAccessSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "SourceAccessSettings", columns: table => new {
            SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
            Mode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
            TokenAuthority = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
            TokenCiphertext = table.Column<byte[]>(type: "varbinary(max)", nullable: true)
        }, constraints: table => {
            table.PrimaryKey("PK_SourceAccessSettings", x => x.SourceId);
            table.ForeignKey("FK_SourceAccessSettings_DiscoverySources_SourceId", x => x.SourceId,
                "DiscoverySources", "Id", onDelete: ReferentialAction.Cascade);
        });
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "SourceAccessSettings");
}
