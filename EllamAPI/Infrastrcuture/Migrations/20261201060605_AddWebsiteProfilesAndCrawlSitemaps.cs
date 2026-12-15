using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddWebsiteProfilesAndCrawlSitemaps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StopReason",
                table: "CrawlRuns",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CrawlSitemaps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Url = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    UrlHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Offset = table.Column<int>(type: "int", nullable: false),
                    DocumentSha256 = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Completed = table.Column<bool>(type: "bit", nullable: false),
                    OptionalProbe = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CrawlSitemaps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CrawlSitemaps_CrawlRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "CrawlRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WebsiteProfileVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceRevision = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    RulesJson = table.Column<string>(type: "nvarchar(max)", maxLength: 32000, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ApprovedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebsiteProfileVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebsiteProfileVersions_DiscoverySources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "DiscoverySources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSitemaps_RunId_Completed",
                table: "CrawlSitemaps",
                columns: new[] { "RunId", "Completed" });

            migrationBuilder.CreateIndex(
                name: "IX_CrawlSitemaps_RunId_UrlHash",
                table: "CrawlSitemaps",
                columns: new[] { "RunId", "UrlHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteProfileVersions_SourceId",
                table: "WebsiteProfileVersions",
                column: "SourceId",
                unique: true,
                filter: "[IsActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteProfileVersions_SourceId_Version",
                table: "WebsiteProfileVersions",
                columns: new[] { "SourceId", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CrawlSitemaps");

            migrationBuilder.DropTable(
                name: "WebsiteProfileVersions");

            migrationBuilder.DropColumn(
                name: "StopReason",
                table: "CrawlRuns");
        }
    }
}
