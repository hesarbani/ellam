BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217110000_ProductPriceVersions'
)
BEGIN
    IF OBJECT_ID('dbo.ProductPriceVersions', 'U') IS NULL
    BEGIN
        CREATE TABLE dbo.ProductPriceVersions (
            ProductId uniqueidentifier NOT NULL,
            Revision int NOT NULL,
            ActorId nvarchar(450) NOT NULL,
            RecordedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
            PriceModel int NOT NULL,
            PriceAmount decimal(18,2) NULL,
            MinimumOrderQuantity decimal(18,3) NOT NULL,
            PriceUnit nvarchar(40) NOT NULL,
            CurrencyCode nvarchar(3) NULL,
            PriceValidFrom date NULL,
            PriceValidTo date NULL,
            PricingRule nvarchar(300) NOT NULL,
            TiersJson nvarchar(max) NOT NULL CHECK (ISJSON(TiersJson)=1),
            PRIMARY KEY (ProductId, Revision)
        );
        INSERT dbo.ProductPriceVersions
            (ProductId, Revision, ActorId, PriceModel, PriceAmount, MinimumOrderQuantity,
             PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, TiersJson)
        SELECT Id, 1, 'migration', PriceModel, PriceAmount, MinimumOrderQuantity,
               PriceUnit, CurrencyCode, PriceValidFrom, PriceValidTo, PricingRule, '[]'
        FROM dbo.Products;
    END
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217110000_ProductPriceVersions'
)
BEGIN
    EXEC(N'CREATE OR ALTER TRIGGER dbo.ProtectProductPriceVersions
    ON dbo.ProductPriceVersions INSTEAD OF UPDATE, DELETE
    AS BEGIN
        THROW 51000, ''Product price history is immutable.'', 1;
    END');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217110000_ProductPriceVersions'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217110000_ProductPriceVersions', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217120000_SalesDocuments'
)
BEGIN
    IF OBJECT_ID(N'dbo.SalesLinks', N'U') IS NULL
    CREATE TABLE dbo.SalesLinks(
        OpportunityId uniqueidentifier PRIMARY KEY REFERENCES dbo.Opportunities(Id) ON DELETE CASCADE,
        ContactId uniqueidentifier NOT NULL REFERENCES dbo.Contacts(Id)
    );
    IF OBJECT_ID(N'dbo.SalesEvents', N'U') IS NULL
    CREATE TABLE dbo.SalesEvents(
        OpportunityId uniqueidentifier NOT NULL, Revision int NOT NULL,
        ActionName varchar(20) NOT NULL, StageName varchar(20) NOT NULL,
        ActorId nvarchar(450) NOT NULL, AssignedTo nvarchar(150) NOT NULL,
        OccurredAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
        PRIMARY KEY(OpportunityId,Revision)
    );
    IF OBJECT_ID(N'dbo.SalesQuotes', N'U') IS NULL
    CREATE TABLE dbo.SalesQuotes(
        OpportunityId uniqueidentifier NOT NULL REFERENCES dbo.Opportunities(Id),
        VersionNo int NOT NULL, Revision int NOT NULL, PriceRevision int NOT NULL,
        ProductId uniqueidentifier NOT NULL, ContactId uniqueidentifier NOT NULL,
        Quantity decimal(19,3) NOT NULL CHECK(Quantity>0), PriceUnit nvarchar(40) NOT NULL,
        UnitPrice decimal(18,2) NOT NULL CHECK(UnitPrice>=0),
        Total decimal(18,2) NOT NULL CHECK(Total>=0), CurrencyCode varchar(3) NOT NULL,
        Terms nvarchar(1000) NOT NULL, ValidUntil date NOT NULL,
        PRIMARY KEY(OpportunityId,VersionNo), UNIQUE(OpportunityId,Revision)
    );
    IF OBJECT_ID(N'dbo.SalesContracts', N'U') IS NULL
    CREATE TABLE dbo.SalesContracts(
        OpportunityId uniqueidentifier PRIMARY KEY, VersionNo int NOT NULL,
        ContractNumber nvarchar(80) NOT NULL UNIQUE, Revision int NOT NULL,
        FOREIGN KEY(OpportunityId,VersionNo) REFERENCES dbo.SalesQuotes(OpportunityId,VersionNo)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217120000_SalesDocuments'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217120000_SalesDocuments', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217130000_DiscoveryPlans'
)
BEGIN
    CREATE TABLE dbo.DiscoveryPlans (
        RunId uniqueidentifier PRIMARY KEY REFERENCES dbo.CrawlRuns(Id),
        SegmentId uniqueidentifier NOT NULL REFERENCES dbo.CustomerSegments(Id),
        SegmentRevision int NOT NULL,
        ActorId nvarchar(450) NOT NULL
    );
    CREATE TABLE dbo.DiscoveryCandidates (
        Id uniqueidentifier PRIMARY KEY,
        RunId uniqueidentifier NOT NULL REFERENCES dbo.DiscoveryPlans(RunId),
        UrlHash char(64) NOT NULL,
        Payload nvarchar(max) NOT NULL,
        Decision varchar(10) NULL CHECK (Decision IN ('Approved','Rejected')),
        ReviewedBy nvarchar(450) NULL,
        ReviewedAt datetimeoffset NULL,
        OrganizationId uniqueidentifier NULL REFERENCES dbo.Organizations(Id),
        UNIQUE(RunId, UrlHash)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217130000_DiscoveryPlans'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217130000_DiscoveryPlans', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217140000_ContactChanges'
)
BEGIN
    CREATE TABLE dbo.ContactChanges (
        Id bigint IDENTITY PRIMARY KEY,
        ContactId uniqueidentifier NOT NULL REFERENCES dbo.Contacts(Id) ON DELETE CASCADE,
        FieldName varchar(30) NOT NULL,
        NewValue nvarchar(200) NULL,
        ActorId nvarchar(450) NOT NULL,
        RecordedAt datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET()
    );
    CREATE INDEX IX_ContactChanges_Contact ON dbo.ContactChanges(ContactId,Id DESC);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217140000_ContactChanges'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217140000_ContactChanges', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217180000_DiscoveryTemplates'
)
BEGIN
    CREATE TABLE dbo.DiscoveryTemplates (
        Id uniqueidentifier PRIMARY KEY,
        Name nvarchar(120) NOT NULL,
        SourceId uniqueidentifier NOT NULL REFERENCES dbo.DiscoverySources(Id),
        SourceRevision int NOT NULL,
        AccessRevision int NOT NULL,
        SegmentId uniqueidentifier NOT NULL REFERENCES dbo.CustomerSegments(Id),
        SegmentRevision int NOT NULL,
        StartUrl nvarchar(2000) NOT NULL,
        MaxPages int NOT NULL CHECK(MaxPages BETWEEN 1 AND 200),
        MaxDepth int NOT NULL CHECK(MaxDepth BETWEEN 0 AND 5),
        CreatedBy nvarchar(450) NOT NULL, CreatedAt datetimeoffset NOT NULL,
        ArchivedBy nvarchar(450), ArchivedAt datetimeoffset
    );
    CREATE TABLE dbo.DiscoveryTemplateRuns (
        RunId uniqueidentifier PRIMARY KEY REFERENCES dbo.DiscoveryPlans(RunId),
        TemplateId uniqueidentifier NOT NULL REFERENCES dbo.DiscoveryTemplates(Id)
    );
    CREATE INDEX IX_DiscoveryTemplateRuns_TemplateId ON dbo.DiscoveryTemplateRuns(TemplateId);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217180000_DiscoveryTemplates'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217180000_DiscoveryTemplates', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217190000_BridgeDelivery'
)
BEGIN
    ALTER TABLE CommunicationMessages DROP CONSTRAINT CK_CommunicationMessage_State;
    ALTER TABLE CommunicationMessages ADD CONSTRAINT CK_CommunicationMessage_State CHECK (
      [Direction] IN ('Inbound','Outbound') AND [Status] IN ('Unread','Read','Draft','Sent','Failed','Closed','Sending','Unconfirmed','Delivered','Undeliverable'));
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217190000_BridgeDelivery'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217190000_BridgeDelivery', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217192000_CampaignDispatch'
)
BEGIN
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
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217192000_CampaignDispatch'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217192000_CampaignDispatch', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217200000_LoginLimits'
)
BEGIN
    CREATE TABLE dbo.LoginLimits(
        PeerHash binary(32) NOT NULL PRIMARY KEY,
        ResetAt datetimeoffset NOT NULL,
        Attempts tinyint NOT NULL CHECK(Attempts BETWEEN 1 AND 10)
    );
    CREATE INDEX IX_LoginLimits_ResetAt ON dbo.LoginLimits(ResetAt);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261217200000_LoginLimits'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261217200000_LoginLimits', N'10.0.16');
END;

COMMIT;
GO
