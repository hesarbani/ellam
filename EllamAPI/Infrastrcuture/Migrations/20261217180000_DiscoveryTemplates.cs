using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217180000_DiscoveryTemplates")]
public sealed class DiscoveryTemplates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE dbo.DiscoveryTemplates (
            Id uniqueidentifier PRIMARY KEY,
            Name nvarchar(120) NOT NULL,
            SourceId uniqueidentifier NOT NULL REFERENCES dbo.DiscoverySources(Id),
            SourceRevision int NOT NULL,
            AccessRevision int NOT NULL,
            SegmentId uniqueidentifier NOT NULL REFERENCES dbo.CustomerSegments(Id),
            SegmentRevision int NOT NULL,
            StartUrl nvarchar(2000) NOT NULL,
            MaxPages int NOT NULL CHECK(MaxPages BETWEEN 1 AND 200),
            MaxDepth int NOT NULL CHECK(MaxDepth BETWEEN 0 AND 5),
            CreatedBy nvarchar(450) NOT NULL, CreatedAt datetimeoffset NOT NULL,
            ArchivedBy nvarchar(450), ArchivedAt datetimeoffset
        );
        CREATE TABLE dbo.DiscoveryTemplateRuns (
            RunId uniqueidentifier PRIMARY KEY REFERENCES dbo.DiscoveryPlans(RunId),
            TemplateId uniqueidentifier NOT NULL REFERENCES dbo.DiscoveryTemplates(Id)
        );
        CREATE INDEX IX_DiscoveryTemplateRuns_TemplateId ON dbo.DiscoveryTemplateRuns(TemplateId);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE dbo.DiscoveryTemplateRuns;
        DROP TABLE dbo.DiscoveryTemplates;
        """);
}
