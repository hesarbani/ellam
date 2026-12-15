using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceAdvertisements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SourceAdvertisements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExternalId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: true),
                    SourceCategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CategoryPathJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceAdvertisements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceAdvertisements_DiscoverySources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "DiscoverySources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SourceAdvertisements_SourceCategories_SourceCategoryId",
                        column: x => x.SourceCategoryId,
                        principalTable: "SourceCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SourceAdvertisementPhones",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdvertisementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceAdvertisementPhones", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceAdvertisementPhones_SourceAdvertisements_AdvertisementId",
                        column: x => x.AdvertisementId,
                        principalTable: "SourceAdvertisements",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SourceAdvertisementPhones_AdvertisementId_Number",
                table: "SourceAdvertisementPhones",
                columns: new[] { "AdvertisementId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceAdvertisements_SourceCategoryId",
                table: "SourceAdvertisements",
                column: "SourceCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_SourceAdvertisements_SourceId_ExternalId",
                table: "SourceAdvertisements",
                columns: new[] { "SourceId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceAdvertisements_SourceId_ObservedAt",
                table: "SourceAdvertisements",
                columns: new[] { "SourceId", "ObservedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SourceAdvertisementPhones");

            migrationBuilder.DropTable(
                name: "SourceAdvertisements");
        }
    }
}
