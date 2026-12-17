using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastrcuture.Migrations
{
    /// <inheritdoc />
    public partial class CommunicationGateways : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CommunicationMessage_State",
                table: "CommunicationMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommunicationChannel_Type",
                table: "CommunicationChannels");

            migrationBuilder.AddColumn<Guid>(
                name: "ReplyToId",
                table: "CommunicationMessages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThreadKey",
                table: "CommunicationMessages",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignedTo",
                table: "CommunicationChannels",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DailyLimit",
                table: "CommunicationChannels",
                type: "int",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.AddColumn<int>(
                name: "IntervalSeconds",
                table: "CommunicationChannels",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LastError",
                table: "CommunicationChannels",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkEnd",
                table: "CommunicationChannels",
                type: "nvarchar(5)",
                maxLength: 5,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkStart",
                table: "CommunicationChannels",
                type: "nvarchar(5)",
                maxLength: 5,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommunicationMessages_ChannelId_ThreadKey_CreatedAt",
                table: "CommunicationMessages",
                columns: new[] { "ChannelId", "ThreadKey", "CreatedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommunicationMessage_State",
                table: "CommunicationMessages",
                sql: "[Direction] IN ('Inbound','Outbound') AND [Status] IN ('Unread','Read','Draft','Sent','Failed','Closed','Sending')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommunicationChannel_Type",
                table: "CommunicationChannels",
                sql: "[Type] IN ('WebForm','Email','Sms','Phone','Manual','Messaging','WhatsApp','Telegram','Instagram','Bale','Eitaa','Rubika','LiveChat','Webhook') AND [Direction] IN ('Inbound','Outbound','Both') AND [Status] IN ('Disconnected','Configured','Active','Disabled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CommunicationMessages_ChannelId_ThreadKey_CreatedAt",
                table: "CommunicationMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommunicationMessage_State",
                table: "CommunicationMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CommunicationChannel_Type",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "ReplyToId",
                table: "CommunicationMessages");

            migrationBuilder.DropColumn(
                name: "ThreadKey",
                table: "CommunicationMessages");

            migrationBuilder.DropColumn(
                name: "AssignedTo",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "DailyLimit",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "IntervalSeconds",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "LastError",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "WorkEnd",
                table: "CommunicationChannels");

            migrationBuilder.DropColumn(
                name: "WorkStart",
                table: "CommunicationChannels");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommunicationMessage_State",
                table: "CommunicationMessages",
                sql: "[Direction] IN ('Inbound','Outbound') AND [Status] IN ('Unread','Read','Draft','Sent','Failed','Closed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CommunicationChannel_Type",
                table: "CommunicationChannels",
                sql: "[Type] IN ('WebForm','Email','Sms','Phone','Manual','Messaging') AND [Direction] IN ('Inbound','Outbound','Both') AND [Status] IN ('Disconnected','Configured','Active','Disabled')");
        }
    }
}
