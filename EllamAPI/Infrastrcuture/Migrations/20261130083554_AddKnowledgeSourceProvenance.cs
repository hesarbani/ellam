using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeSourceProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceFileId",
                table: "KnowledgeDocumentVersion",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceFileName",
                table: "KnowledgeDocumentVersion",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "SourceFileId",
                table: "KnowledgeDocument",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceFileName",
                table: "KnowledgeDocument",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceFileId",
                table: "KnowledgeDocumentVersion");

            migrationBuilder.DropColumn(
                name: "SourceFileName",
                table: "KnowledgeDocumentVersion");

            migrationBuilder.DropColumn(
                name: "SourceFileId",
                table: "KnowledgeDocument");

            migrationBuilder.DropColumn(
                name: "SourceFileName",
                table: "KnowledgeDocument");
        }
    }
}
