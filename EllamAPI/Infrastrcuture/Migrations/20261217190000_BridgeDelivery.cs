using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217190000_BridgeDelivery")]
public sealed class BridgeDelivery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE CommunicationMessages DROP CONSTRAINT CK_CommunicationMessage_State;
        ALTER TABLE CommunicationMessages ADD CONSTRAINT CK_CommunicationMessage_State CHECK (
          [Direction] IN ('Inbound','Outbound') AND [Status] IN ('Unread','Read','Draft','Sent','Failed','Closed','Sending','Unconfirmed','Delivered','Undeliverable'));
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE CommunicationMessages DROP CONSTRAINT CK_CommunicationMessage_State;
        ALTER TABLE CommunicationMessages ADD CONSTRAINT CK_CommunicationMessage_State CHECK (
          [Direction] IN ('Inbound','Outbound') AND [Status] IN ('Unread','Read','Draft','Sent','Failed','Closed','Sending'));
        """);
}
