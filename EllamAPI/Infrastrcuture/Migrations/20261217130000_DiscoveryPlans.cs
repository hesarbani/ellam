using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217130000_DiscoveryPlans")]
public sealed class DiscoveryPlans : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.DiscoveryPlans (
            RunId uniqueidentifier PRIMARY KEY REFERENCES dbo.CrawlRuns(Id),
            SegmentId uniqueidentifier NOT NULL REFERENCES dbo.CustomerSegments(Id),
            SegmentRevision int NOT NULL,
            ActorId nvarchar(450) NOT NULL
        );
        CREATE TABLE dbo.DiscoveryCandidates (
            Id uniqueidentifier PRIMARY KEY,
            RunId uniqueidentifier NOT NULL REFERENCES dbo.DiscoveryPlans(RunId),
            UrlHash char(64) NOT NULL,
            Payload nvarchar(max) NOT NULL,
            Decision varchar(10) NULL CHECK (Decision IN ('Approved','Rejected')),
            ReviewedBy nvarchar(450) NULL,
            ReviewedAt datetimeoffset NULL,
            OrganizationId uniqueidentifier NULL REFERENCES dbo.Organizations(Id),
            UNIQUE(RunId, UrlHash)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE dbo.DiscoveryCandidates;
        DROP TABLE dbo.DiscoveryPlans;
        """);
}
