using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class EnforceQueueKindIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Refuse to reinterpret old kinds; operators must investigate them.
            // The lock prevents old binaries from inserting an invalid row between
            // validation and installation of the check constraint.
            migrationBuilder.Sql(@"IF EXISTS (SELECT 1 FROM [QueuedJobs] WITH (TABLOCKX, HOLDLOCK)
                WHERE DATALENGTH([Kind]) = 0 OR DATALENGTH([Kind]) <> 2 * LEN([Kind])
                   OR [Kind] COLLATE Latin1_General_100_BIN2 LIKE '%[^-A-Za-z0-9_.]%')
                THROW 51000, 'Invalid legacy queue kind; investigate before migration.', 1;");
            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "QueuedJobs",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                collation: "Latin1_General_100_BIN2",
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100);

            migrationBuilder.AddCheckConstraint(
                name: "CK_QueuedJobs_Kind",
                table: "QueuedJobs",
                sql: "DATALENGTH([Kind]) > 0 AND DATALENGTH([Kind]) = 2 * LEN([Kind]) AND [Kind] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^-A-Za-z0-9_.]%'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_QueuedJobs_Kind",
                table: "QueuedJobs");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "QueuedJobs",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100,
                oldCollation: "Latin1_General_100_BIN2");
        }
    }
}
