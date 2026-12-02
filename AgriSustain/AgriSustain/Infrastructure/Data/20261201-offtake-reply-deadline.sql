IF COL_LENGTH('dbo.ContractVersion', 'ReplyByUtc') IS NULL
    ALTER TABLE dbo.ContractVersion ADD ReplyByUtc datetime2 NULL;
GO

-- Use the actual buyer submission time for drafts that were sent later.
UPDATE v
SET ReplyByUtc = DATEADD(day, 7, COALESCE(s.SentAt, v.CreatedAt))
FROM dbo.ContractVersion AS v
JOIN dbo.B2BContract AS c ON c.B2BContractId = v.B2BContractId AND c.CurrentVersionNo = v.VersionNo
OUTER APPLY (
    SELECT MAX(sig.ConfirmedAt) AS SentAt
    FROM dbo.ContractSignature AS sig
    WHERE sig.ContractVersionId = v.ContractVersionId AND sig.PartyRole IN ('WholesaleBuyer', 'Buyer')
) AS s
WHERE v.ReplyByUtc IS NULL AND c.Status IN ('PendingApproval', 'Negotiating', 'UnderNegotiation');
GO
