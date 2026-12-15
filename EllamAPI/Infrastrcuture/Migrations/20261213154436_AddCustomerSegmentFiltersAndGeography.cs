using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerSegmentFiltersAndGeography : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "CategoryIdsJson", table: "CustomerSegments", type: "nvarchar(max)", maxLength: 8000, nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "ProvincesJson", table: "CustomerSegments", type: "nvarchar(4000)", maxLength: 4000, nullable: false, defaultValue: "[]");
            migrationBuilder.AddColumn<string>(name: "CitiesJson", table: "CustomerSegments", type: "nvarchar(4000)", maxLength: 4000, nullable: false, defaultValue: "[]");
            migrationBuilder.Sql("UPDATE [CustomerSegments] SET [CategoryIdsJson] = CASE WHEN [CategoryId] IS NULL THEN N'[]' ELSE N'[\"' + CONVERT(nvarchar(36), [CategoryId]) + N'\"]' END, [ProvincesJson] = CASE WHEN [Province] = N'' THEN N'[]' ELSE N'[\"' + STRING_ESCAPE([Province], 'json') + N'\"]' END, [CitiesJson] = CASE WHEN [City] = N'' THEN N'[]' ELSE N'[\"' + STRING_ESCAPE([City], 'json') + N'\"]' END;");
            migrationBuilder.CreateTable(name: "WorkspaceGeographyOptions", columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Province = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            }, constraints: table => table.PrimaryKey("PK_WorkspaceGeographyOptions", x => x.Id));
            migrationBuilder.CreateIndex(name: "IX_WorkspaceGeographyOptions_Province_City", table: "WorkspaceGeographyOptions", columns: new[] { "Province", "City" }, unique: true);
            migrationBuilder.Sql(@"
INSERT INTO [WorkspaceGeographyOptions] ([Id], [Province], [City], [UpdatedAt])
SELECT NEWID(), x.[Province], x.[City], SYSUTCDATETIME()
FROM (VALUES
(N'آذربایجان شرقی',N''),(N'آذربایجان شرقی',N'تبریز'),(N'آذربایجان غربی',N''),(N'آذربایجان غربی',N'ارومیه'),
(N'اردبیل',N''),(N'اردبیل',N'اردبیل'),(N'اصفهان',N''),(N'اصفهان',N'اصفهان'),(N'البرز',N''),(N'البرز',N'کرج'),
(N'ایلام',N''),(N'ایلام',N'ایلام'),(N'بوشهر',N''),(N'بوشهر',N'بوشهر'),(N'تهران',N''),(N'تهران',N'تهران'),
(N'چهارمحال و بختیاری',N''),(N'چهارمحال و بختیاری',N'شهرکرد'),(N'خراسان جنوبی',N''),(N'خراسان جنوبی',N'بیرجند'),
(N'خراسان رضوی',N''),(N'خراسان رضوی',N'مشهد'),(N'خراسان شمالی',N''),(N'خراسان شمالی',N'بجنورد'),
(N'خوزستان',N''),(N'خوزستان',N'اهواز'),(N'زنجان',N''),(N'زنجان',N'زنجان'),(N'سمنان',N''),(N'سمنان',N'سمنان'),
(N'سیستان و بلوچستان',N''),(N'سیستان و بلوچستان',N'زاهدان'),(N'فارس',N''),(N'فارس',N'شیراز'),
(N'قزوین',N''),(N'قزوین',N'قزوین'),(N'قم',N''),(N'قم',N'قم'),(N'کردستان',N''),(N'کردستان',N'سنندج'),
(N'کرمان',N''),(N'کرمان',N'کرمان'),(N'کرمانشاه',N''),(N'کرمانشاه',N'کرمانشاه'),
(N'کهگیلویه و بویراحمد',N''),(N'کهگیلویه و بویراحمد',N'یاسوج'),(N'گلستان',N''),(N'گلستان',N'گرگان'),
(N'گیلان',N''),(N'گیلان',N'رشت'),(N'لرستان',N''),(N'لرستان',N'خرم‌آباد'),(N'مازندران',N''),(N'مازندران',N'ساری'),
(N'مرکزی',N''),(N'مرکزی',N'اراک'),(N'هرمزگان',N''),(N'هرمزگان',N'بندرعباس'),(N'همدان',N''),(N'همدان',N'همدان'),
(N'یزد',N''),(N'یزد',N'یزد')
) AS x([Province], [City]);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "WorkspaceGeographyOptions");
            migrationBuilder.DropColumn(name: "CategoryIdsJson", table: "CustomerSegments");
            migrationBuilder.DropColumn(name: "ProvincesJson", table: "CustomerSegments");
            migrationBuilder.DropColumn(name: "CitiesJson", table: "CustomerSegments");
        }
    }
}
