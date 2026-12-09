-- UC-RC-04 Track Orders: retail customer cancels a farm part of an order or asks the farm to cancel it.
-- Safe to run more than once.
IF COL_LENGTH('dbo.SellerOrder', 'CancelRequestStatus') IS NULL
    ALTER TABLE dbo.SellerOrder ADD CancelRequestStatus nvarchar(20) NULL;
IF COL_LENGTH('dbo.SellerOrder', 'CancelRequestReason') IS NULL
    ALTER TABLE dbo.SellerOrder ADD CancelRequestReason nvarchar(500) NULL;
IF COL_LENGTH('dbo.SellerOrder', 'CancelRequestedAt') IS NULL
    ALTER TABLE dbo.SellerOrder ADD CancelRequestedAt datetime2 NULL;
IF COL_LENGTH('dbo.SellerOrder', 'CancelRespondedAt') IS NULL
    ALTER TABLE dbo.SellerOrder ADD CancelRespondedAt datetime2 NULL;
