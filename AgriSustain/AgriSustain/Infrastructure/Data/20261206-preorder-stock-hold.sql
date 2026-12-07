-- UC-FAR-05 / UC-MKT-02: harvest of a season with a pre-order campaign is kept for the pre-orders (shown out of
-- stock) until the Farmer opens the rest for ordinary sale. Safe to run more than once.
IF COL_LENGTH('dbo.HarvestBatch', 'PreOrderHeldQuantity') IS NULL
    ALTER TABLE dbo.HarvestBatch ADD PreOrderHeldQuantity decimal(18, 3) NOT NULL
        CONSTRAINT DF_HarvestBatch_PreOrderHeldQuantity DEFAULT (0);
IF COL_LENGTH('dbo.PreOrderCampaign', 'StockReleasedAt') IS NULL
    ALTER TABLE dbo.PreOrderCampaign ADD StockReleasedAt datetime2 NULL;
