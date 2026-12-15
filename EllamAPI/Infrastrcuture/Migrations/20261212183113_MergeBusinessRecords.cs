using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class MergeBusinessRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Organizations_SourceId_SourceUrlHash", table: "Organizations");
            migrationBuilder.AddColumn<Guid>(
                name: "MergedIntoOrganizationId",
                table: "Organizations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Organizations",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_MergedIntoOrganizationId",
                table: "Organizations",
                column: "MergedIntoOrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_SourceId_SourceUrlHash",
                table: "Organizations",
                columns: new[] { "SourceId", "SourceUrlHash" },
                unique: true,
                filter: "[SourceId] IS NOT NULL AND [MergedIntoOrganizationId] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Organizations_Organizations_MergedIntoOrganizationId",
                table: "Organizations",
                column: "MergedIntoOrganizationId",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Organizations_SourceId_SourceUrlHash", table: "Organizations");
            migrationBuilder.DropForeignKey(
                name: "FK_Organizations_Organizations_MergedIntoOrganizationId",
                table: "Organizations");

            migrationBuilder.DropIndex(
                name: "IX_Organizations_MergedIntoOrganizationId",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "MergedIntoOrganizationId",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Organizations");

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_SourceId_SourceUrlHash",
                table: "Organizations",
                columns: new[] { "SourceId", "SourceUrlHash" },
                unique: true,
                filter: "[SourceId] IS NOT NULL");
        }
    }
}
