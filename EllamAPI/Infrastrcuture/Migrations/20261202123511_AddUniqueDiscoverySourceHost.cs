using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueDiscoverySourceHost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceHostKey",
                table: "DiscoverySources",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            // Preserve legacy duplicate rows and their dependent crawl history. One row
            // owns the unique key; the remaining rows are checked by the repository.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM DiscoverySources WHERE LOWER(LTRIM(RTRIM(BaseUrl))) NOT LIKE 'https://%')
    THROW 51000, 'Existing source URL requires manual normalization before migration.', 1;
SELECT Id, LOWER(LEFT(rest, PATINDEX('%[/\?#]%', rest + '/') - 1)) AS authority
INTO #source_hosts
FROM (SELECT Id, SUBSTRING(LTRIM(RTRIM(BaseUrl)), 9, 1000) AS rest FROM DiscoverySources) s;
IF EXISTS (SELECT 1 FROM #source_hosts WHERE authority = '' OR authority LIKE '%@%' OR authority COLLATE Latin1_General_100_BIN2 LIKE '%[^ -~]%')
    THROW 51000, 'Existing source host requires manual normalization before migration.', 1;
UPDATE #source_hosts SET authority = LEFT(authority, LEN(authority)-4) WHERE RIGHT(authority,4) = ':443';
;WITH ranked AS (
 SELECT s.Id, h.authority, ROW_NUMBER() OVER (PARTITION BY h.authority ORDER BY s.CreatedAt, s.Id) AS n
 FROM DiscoverySources s JOIN #source_hosts h ON h.Id = s.Id
)
UPDATE s SET SourceHostKey = r.authority FROM DiscoverySources s JOIN ranked r ON r.Id=s.Id WHERE r.n=1;
DROP TABLE #source_hosts;");

            migrationBuilder.CreateIndex(
                name: "IX_DiscoverySources_SourceHostKey",
                table: "DiscoverySources",
                column: "SourceHostKey",
                unique: true,
                filter: "[SourceHostKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DiscoverySources_SourceHostKey",
                table: "DiscoverySources");

            migrationBuilder.DropColumn(
                name: "SourceHostKey",
                table: "DiscoverySources");
        }
    }
}
