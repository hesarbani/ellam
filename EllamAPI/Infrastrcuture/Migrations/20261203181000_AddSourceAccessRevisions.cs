using Infrastrcuture;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261203181000_AddSourceAccessRevisions")]
public sealed class AddSourceAccessRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "Revision", table: "SourceAccessSettings", type: "int", nullable: false, defaultValue: 1);
        migrationBuilder.AddColumn<int>(name: "AccessRevision", table: "CrawlRuns", type: "int", nullable: false, defaultValue: 0);
        // Existing public crawls may continue; protected old runs remain mismatched and stop.
        migrationBuilder.Sql("UPDATE r SET AccessRevision = s.Revision FROM CrawlRuns r INNER JOIN SourceAccessSettings s ON s.SourceId = r.SourceId WHERE s.Mode = 'Public'");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "AccessRevision", table: "CrawlRuns");
        migrationBuilder.DropColumn(name: "Revision", table: "SourceAccessSettings");
    }
}
