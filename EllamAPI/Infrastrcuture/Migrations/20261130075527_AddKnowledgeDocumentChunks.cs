using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeDocumentChunks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KnowledgeDocumentChunk",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeDocumentChunk", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KnowledgeDocumentChunk_KnowledgeDocument_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "KnowledgeDocument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocumentChunk_DocumentId_Revision_Position",
                table: "KnowledgeDocumentChunk",
                columns: new[] { "DocumentId", "Revision", "Position" },
                unique: true);
            migrationBuilder.Sql(@";WITH n AS (SELECT 0 AS position UNION ALL SELECT position + 1000 FROM n WHERE position + 1000 < 50000)
                INSERT INTO [KnowledgeDocumentChunk] ([Id], [DocumentId], [Revision], [Position], [Content])
                SELECT NEWID(), d.[Id], d.[Revision], n.position, SUBSTRING(d.[Content], n.position + 1, 1000)
                FROM [KnowledgeDocument] d CROSS JOIN n WHERE d.[Status] = N'Approved' AND n.position < LEN(d.[Content]) OPTION (MAXRECURSION 50);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KnowledgeDocumentChunk");
        }
    }
}
