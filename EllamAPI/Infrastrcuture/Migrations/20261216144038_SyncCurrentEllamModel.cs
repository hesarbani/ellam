using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class SyncCurrentEllamModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AudienceSegmentId",
                table: "Campaigns",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Campaigns_AudienceSegmentId",
                table: "Campaigns",
                column: "AudienceSegmentId");

            migrationBuilder.AddForeignKey(
                name: "FK_Campaigns_CustomerSegments_AudienceSegmentId",
                table: "Campaigns",
                column: "AudienceSegmentId",
                principalTable: "CustomerSegments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Campaigns_CustomerSegments_AudienceSegmentId",
                table: "Campaigns");

            migrationBuilder.DropIndex(
                name: "IX_Campaigns_AudienceSegmentId",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "AudienceSegmentId",
                table: "Campaigns");
        }
    }
}
