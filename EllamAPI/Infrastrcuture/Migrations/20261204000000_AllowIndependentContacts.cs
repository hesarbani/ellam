using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261204000000_AllowIndependentContacts")]
public sealed class AllowIndependentContacts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Contacts_Organizations_OrganizationId", table: "Contacts");
        migrationBuilder.DropIndex(name: "IX_Contacts_OrganizationId", table: "Contacts");
        migrationBuilder.AlterColumn<Guid>(name: "OrganizationId", table: "Contacts", type: "uniqueidentifier", nullable: true,
            oldClrType: typeof(Guid), oldType: "uniqueidentifier");
        migrationBuilder.CreateIndex(name: "IX_Contacts_OrganizationId", table: "Contacts", column: "OrganizationId");
        migrationBuilder.AddForeignKey(name: "FK_Contacts_Organizations_OrganizationId", table: "Contacts", column: "OrganizationId", principalTable: "Organizations", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [Contacts] WHERE [OrganizationId] IS NULL) THROW 51000, 'Independent contacts must be assigned to an organization before rollback.', 1;");
        migrationBuilder.DropForeignKey(name: "FK_Contacts_Organizations_OrganizationId", table: "Contacts");
        migrationBuilder.DropIndex(name: "IX_Contacts_OrganizationId", table: "Contacts");
        migrationBuilder.AlterColumn<Guid>(name: "OrganizationId", table: "Contacts", type: "uniqueidentifier", nullable: false,
            oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
        migrationBuilder.CreateIndex(name: "IX_Contacts_OrganizationId", table: "Contacts", column: "OrganizationId");
        migrationBuilder.AddForeignKey(name: "FK_Contacts_Organizations_OrganizationId", table: "Contacts", column: "OrganizationId", principalTable: "Organizations", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
    }
}
