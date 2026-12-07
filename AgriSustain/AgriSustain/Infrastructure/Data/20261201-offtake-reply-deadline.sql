IF COL_LENGTH('dbo.ContractVersion', 'ResponseDueAtUtc') IS NULL
    ALTER TABLE dbo.ContractVersion ADD ResponseDueAtUtc datetime2 NULL;
GO

IF COL_LENGTH('dbo.ContractVersion', 'ReplyByUtc') IS NOT NULL
    EXEC(N'UPDATE dbo.ContractVersion
        SET ResponseDueAtUtc = ReplyByUtc
        WHERE ResponseDueAtUtc IS NULL AND ReplyByUtc IS NOT NULL;');
GO

-- Use the actual buyer submission time for drafts that were sent later.
UPDATE v
SET ResponseDueAtUtc = DATEADD(day, 7, COALESCE(s.SentAt, v.CreatedAt))
FROM dbo.ContractVersion AS v
JOIN dbo.B2BContract AS c ON c.B2BContractId = v.B2BContractId AND c.CurrentVersionNo = v.VersionNo
OUTER APPLY (
    SELECT MAX(sig.ConfirmedAt) AS SentAt
    FROM dbo.ContractSignature AS sig
    WHERE sig.ContractVersionId = v.ContractVersionId AND sig.PartyRole IN ('WholesaleBuyer', 'Buyer')
) AS s
WHERE v.ResponseDueAtUtc IS NULL AND c.Status IN ('PendingApproval', 'Negotiating', 'UnderNegotiation');
GO
