using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddSiteStructureValidationResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WebsiteProfileVersions_SourceId",
                table: "WebsiteProfileVersions");

            migrationBuilder.AddColumn<string>(
                name: "ScopeKey",
                table: "WebsiteProfileVersions",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "legacy");

            migrationBuilder.AddColumn<string>(
                name: "PageType",
                table: "SiteStructureProposals",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ValidationCode",
                table: "SiteStructureProposals",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ValidationConfirmedCount",
                table: "SiteStructureProposals",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ValidationSampleCount",
                table: "SiteStructureProposals",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteProfileVersions_SourceId_ScopeKey",
                table: "WebsiteProfileVersions",
                columns: new[] { "SourceId", "ScopeKey" },
                unique: true,
                filter: "[IsActive] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WebsiteProfileVersions_SourceId_ScopeKey",
                table: "WebsiteProfileVersions");

            migrationBuilder.DropColumn(
                name: "ScopeKey",
                table: "WebsiteProfileVersions");

            migrationBuilder.DropColumn(
                name: "PageType",
                table: "SiteStructureProposals");

            migrationBuilder.DropColumn(
                name: "ValidationCode",
                table: "SiteStructureProposals");

            migrationBuilder.DropColumn(
                name: "ValidationConfirmedCount",
                table: "SiteStructureProposals");

            migrationBuilder.DropColumn(
                name: "ValidationSampleCount",
                table: "SiteStructureProposals");

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteProfileVersions_SourceId",
                table: "WebsiteProfileVersions",
                column: "SourceId",
                unique: true,
                filter: "[IsActive] = 1");
        }
    }
}
