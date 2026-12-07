-- UC-FAR-05 Manage Pre-Order Campaign / UC-RC-09 Place and Manage Pre-Order (BR-PRE-01..06).
-- Safe to run more than once. StartDate = first selling day, EndDate = order cut-off day (both Vietnam dates).
IF COL_LENGTH('dbo.PreOrderCampaign', 'DeliveryFrom') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD DeliveryFrom date NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'DeliveryTo') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD DeliveryTo date NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'MaxPerCustomer') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD MaxPerCustomer decimal(18, 3) NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'RescheduledAt') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD RescheduledAt datetime2 NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'RescheduleReason') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD RescheduleReason nvarchar(500) NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'CancelReason') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD CancelReason nvarchar(500) NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'CreatedAt') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD CreatedAt datetime2 NULL;
IF COL_LENGTH('dbo.PreOrderCampaign', 'UpdatedAt') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD UpdatedAt datetime2 NULL;
