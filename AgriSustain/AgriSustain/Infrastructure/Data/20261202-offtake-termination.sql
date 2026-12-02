IF COL_LENGTH('dbo.ContractTerminationRequest', 'RequestKind') IS NULL
    ALTER TABLE dbo.ContractTerminationRequest ADD RequestKind nvarchar(20) NULL;
IF COL_LENGTH('dbo.ContractTerminationRequest', 'SettlementTerms') IS NULL
    ALTER TABLE dbo.ContractTerminationRequest ADD SettlementTerms nvarchar(2000) NULL;
