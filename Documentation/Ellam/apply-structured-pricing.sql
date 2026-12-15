BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [CurrencyCode] nvarchar(3) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [MinimumOrderQuantity] decimal(18,3) NOT NULL DEFAULT 1.0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [PriceModel] int NOT NULL DEFAULT 0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [PriceUnit] nvarchar(40) NOT NULL DEFAULT N'نامشخص';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [PriceValidFrom] date NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    ALTER TABLE [Products] ADD [PriceValidTo] date NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261214091921_AddStructuredProductPricing'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261214091921_AddStructuredProductPricing', N'9.0.11');
END;

COMMIT;
GO

