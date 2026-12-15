using Infrastrcuture;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261205000100_AddDivarContinuousTargets")]
public sealed class AddDivarContinuousTargets : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.AddColumn<string>(name: "TargetUrlsJson", table: "CrawlSchedules", type: "nvarchar(max)", nullable: true);
        m.AddColumn<bool>(name: "ContinuousEnabled", table: "CrawlSchedules", type: "bit", nullable: false, defaultValue: false);
        m.AddColumn<int>(name: "TargetCursor", table: "CrawlSchedules", type: "int", nullable: false, defaultValue: 0);
        m.AddColumn<string>(name: "ListingUrl", table: "CrawlAdvertisementIndex", type: "nvarchar(1000)", maxLength: 1000, nullable: true);
    }
    protected override void Down(MigrationBuilder m)
    {
        m.DropColumn(name: "TargetUrlsJson", table: "CrawlSchedules");
        m.DropColumn(name: "ContinuousEnabled", table: "CrawlSchedules");
        m.DropColumn(name: "TargetCursor", table: "CrawlSchedules");
        m.DropColumn(name: "ListingUrl", table: "CrawlAdvertisementIndex");
    }
}
