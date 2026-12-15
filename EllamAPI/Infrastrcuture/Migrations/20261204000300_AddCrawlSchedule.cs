using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261204000300_AddCrawlSchedule")]
public sealed class AddCrawlSchedule : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.CreateTable("CrawlSchedules", t => new {
            SourceId = t.Column<Guid>("uniqueidentifier", nullable: false), Enabled = t.Column<bool>("bit", nullable: false), ListingUrl = t.Column<string>("nvarchar(1000)", maxLength: 1000, nullable: false), IntervalSeconds = t.Column<int>("int", nullable: false), ProcessingPerMinute = t.Column<int>("int", nullable: false), Revision = t.Column<int>("int", nullable: false), NextRunAt = t.Column<DateTimeOffset>("datetimeoffset", nullable: true), LastRunAt = t.Column<DateTimeOffset>("datetimeoffset", nullable: true), LastErrorCode = t.Column<string>("nvarchar(100)", maxLength: 100, nullable: true)
        }, constraints: t => { t.PrimaryKey("PK_CrawlSchedules", x => x.SourceId); t.ForeignKey("FK_CrawlSchedules_DiscoverySources_SourceId", x => x.SourceId, "DiscoverySources", "Id", onDelete: ReferentialAction.Cascade); t.CheckConstraint("CK_CrawlSchedule_Intervals", "[IntervalSeconds] BETWEEN 60 AND 86400 AND [ProcessingPerMinute] = 1"); });
        m.CreateTable("CrawlAdvertisementIndex", t => new {
            Id = t.Column<Guid>("uniqueidentifier", nullable: false), SourceId = t.Column<Guid>("uniqueidentifier", nullable: false), ExternalId = t.Column<string>("nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"), Url = t.Column<string>("nvarchar(1000)", maxLength: 1000, nullable: false), Status = t.Column<string>("nvarchar(32)", maxLength: 32, nullable: false), CreatedAt = t.Column<DateTimeOffset>("datetimeoffset", nullable: false), UpdatedAt = t.Column<DateTimeOffset>("datetimeoffset", nullable: false), JobId = t.Column<Guid>("uniqueidentifier", nullable: true), SourceRevision = t.Column<int>("int", nullable: false), AccessRevision = t.Column<int>("int", nullable: false), LastErrorCode = t.Column<string>("nvarchar(100)", maxLength: 100, nullable: true)
        }, constraints: t => { t.PrimaryKey("PK_CrawlAdvertisementIndex", x => x.Id); t.ForeignKey("FK_CrawlAdvertisementIndex_DiscoverySources_SourceId", x => x.SourceId, "DiscoverySources", "Id", onDelete: ReferentialAction.Restrict); t.CheckConstraint("CK_CrawlAdvertisementIndex_Status", "[Status] IN ('Pending','Processing','Completed','Skipped','NeedsReview')"); });
        m.CreateIndex("IX_CrawlSchedules_Enabled_NextRunAt", "CrawlSchedules", new[] { "Enabled", "NextRunAt" });
        m.CreateIndex("IX_CrawlAdvertisementIndex_SourceId_ExternalId", "CrawlAdvertisementIndex", new[] { "SourceId", "ExternalId" }, unique: true);
        m.CreateIndex("IX_CrawlAdvertisementIndex_SourceId_Status_CreatedAt", "CrawlAdvertisementIndex", new[] { "SourceId", "Status", "CreatedAt" });
    }
    protected override void Down(MigrationBuilder m) { m.DropTable("CrawlAdvertisementIndex"); m.DropTable("CrawlSchedules"); }
}
