using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddExtractedEntityObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExtractedEntities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceUrl = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    SourceUrlHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    EntityType = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SourceEntityKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    SourceEntityKeyHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    FirstObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractedEntities", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtractedEntities_DiscoverySources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "DiscoverySources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExtractedFieldObservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FieldName = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ValueHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RawValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    NormalizedValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    Evidence = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    Method = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Confidence = table.Column<decimal>(type: "decimal(4,3)", precision: 4, scale: 3, nullable: true),
                    ObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReviewStatus = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ReviewedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Revision = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractedFieldObservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtractedFieldObservations_ExtractedEntities_EntityId",
                        column: x => x.EntityId,
                        principalTable: "ExtractedEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExtractedFieldReviewEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ObservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    Decision = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractedFieldReviewEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtractedFieldReviewEvents_ExtractedFieldObservations_ObservationId",
                        column: x => x.ObservationId,
                        principalTable: "ExtractedFieldObservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedEntities_SourceId_LastObservedAt_Id",
                table: "ExtractedEntities",
                columns: new[] { "SourceId", "LastObservedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedEntities_SourceId_SourceUrlHash_EntityType_SourceEntityKeyHash",
                table: "ExtractedEntities",
                columns: new[] { "SourceId", "SourceUrlHash", "EntityType", "SourceEntityKeyHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedFieldObservations_EntityId_FieldName_ValueHash",
                table: "ExtractedFieldObservations",
                columns: new[] { "EntityId", "FieldName", "ValueHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedFieldObservations_EntityId_ObservedAt_Id",
                table: "ExtractedFieldObservations",
                columns: new[] { "EntityId", "ObservedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedFieldReviewEvents_ObservationId_Revision",
                table: "ExtractedFieldReviewEvents",
                columns: new[] { "ObservationId", "Revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExtractedFieldReviewEvents");

            migrationBuilder.DropTable(
                name: "ExtractedFieldObservations");

            migrationBuilder.DropTable(
                name: "ExtractedEntities");
        }
    }
}
