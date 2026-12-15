-- Apply before deploying the updated API. Preserve unknown historical creation times.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.RefundTransaction','OfftakeCreatedAtUtc') IS NULL
    ALTER TABLE dbo.RefundTransaction ADD OfftakeCreatedAtUtc datetime2(7) NULL;
IF COL_LENGTH('dbo.RefundTransaction','SettlementReadyAtUtc') IS NULL
    ALTER TABLE dbo.RefundTransaction ADD SettlementReadyAtUtc datetime2(7) NULL;
COMMIT;
