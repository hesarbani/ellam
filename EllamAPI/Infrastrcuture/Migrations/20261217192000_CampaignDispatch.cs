using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Infrastrcuture.Migrations;

[DbContext(typeof(EllamDbContext))]
[Migration("20261217192000_CampaignDispatch")]
public sealed class CampaignDispatch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IX_CampaignRecipients_CampaignId_ContactId ON dbo.CampaignRecipients;
        CREATE UNIQUE INDEX IX_CampaignRecipients_CampaignId_CampaignRevision_ContactId
            ON dbo.CampaignRecipients(CampaignId,CampaignRevision,ContactId);
        CREATE TABLE dbo.CampaignSmsReservations (
            MessageId uniqueidentifier PRIMARY KEY REFERENCES dbo.CommunicationMessages(Id),
            CampaignId uniqueidentifier NOT NULL REFERENCES dbo.Campaigns(Id),
            CampaignRevision int NOT NULL,
            ContactId uniqueidentifier NOT NULL REFERENCES dbo.Contacts(Id),
            ChannelRevision int NOT NULL,
            AccountHash char(64) NOT NULL,
            DestinationHash char(64) NOT NULL,
            EstimatedCost decimal(18,2) NOT NULL CHECK(EstimatedCost>0),
            CurrencyCode nvarchar(10) NOT NULL,
            ExpiresAt datetimeoffset NOT NULL,
            ReservedAt datetimeoffset NULL,
            ReleasedAt datetimeoffset NULL
        );
        CREATE UNIQUE INDEX IX_CampaignSms_Active ON dbo.CampaignSmsReservations(CampaignId, DestinationHash)
            WHERE ReleasedAt IS NULL;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS(SELECT 1 FROM dbo.CampaignSmsReservations)
            THROW 51000, 'Archive campaign reservations before reverting.', 1;
        DROP TABLE dbo.CampaignSmsReservations;
        DROP INDEX IX_CampaignRecipients_CampaignId_CampaignRevision_ContactId ON dbo.CampaignRecipients;
        CREATE UNIQUE INDEX IX_CampaignRecipients_CampaignId_ContactId ON dbo.CampaignRecipients(CampaignId,ContactId);
        """);
}
