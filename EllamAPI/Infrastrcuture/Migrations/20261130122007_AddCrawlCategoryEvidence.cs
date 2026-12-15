using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddCrawlCategoryEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CategoryAmbiguous",
                table: "CrawlPages",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceCategoryId",
                table: "CrawlPages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CrawlPages_SourceCategoryId",
                table: "CrawlPages",
                column: "SourceCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_CrawlPages_SourceCategories_SourceCategoryId",
                table: "CrawlPages",
                column: "SourceCategoryId",
                principalTable: "SourceCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CrawlPages_SourceCategories_SourceCategoryId",
                table: "CrawlPages");

            migrationBuilder.DropIndex(
                name: "IX_CrawlPages_SourceCategoryId",
                table: "CrawlPages");

            migrationBuilder.DropColumn(
                name: "CategoryAmbiguous",
                table: "CrawlPages");

            migrationBuilder.DropColumn(
                name: "SourceCategoryId",
                table: "CrawlPages");
        }
    }
}
