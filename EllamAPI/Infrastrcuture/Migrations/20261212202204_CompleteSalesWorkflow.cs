using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class CompleteSalesWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preserve rows written when Completed was enum value 1.
            migrationBuilder.Sql("UPDATE SalesTasks SET Status = 2 WHERE Status = 1;");
            migrationBuilder.AddColumn<Guid>(
                name: "OpportunityId",
                table: "SalesTasks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignedTo",
                table: "Opportunities",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedValue",
                table: "Opportunities",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LostReason",
                table: "Opportunities",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_SalesTasks_OpportunityId",
                table: "SalesTasks",
                column: "OpportunityId");

            migrationBuilder.AddForeignKey(
                name: "FK_SalesTasks_Opportunities_OpportunityId",
                table: "SalesTasks",
                column: "OpportunityId",
                principalTable: "Opportunities",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE SalesTasks SET Status = CASE WHEN Status IN (2, 3) THEN 1 WHEN Status = 1 THEN 1 ELSE 0 END;");
            migrationBuilder.DropForeignKey(
                name: "FK_SalesTasks_Opportunities_OpportunityId",
                table: "SalesTasks");

            migrationBuilder.DropIndex(
                name: "IX_SalesTasks_OpportunityId",
                table: "SalesTasks");

            migrationBuilder.DropColumn(
                name: "OpportunityId",
                table: "SalesTasks");

            migrationBuilder.DropColumn(
                name: "AssignedTo",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "ExpectedValue",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "LostReason",
                table: "Opportunities");
        }
    }
}
