-- UC-FAR-05 / UC-RC-09: "Giao sau khi đủ hàng" — nông trại giữ phần đã có cho khách và đề xuất ngày giao đủ;
-- khách chọn chờ / nhận phần đã có (hoàn phần thiếu) / hủy (hoàn 100%). Safe to run more than once.
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposedQuantity') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposedQuantity decimal(18, 3) NULL;
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposedDeliveryDate') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposedDeliveryDate date NULL;
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposalNote') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposalNote nvarchar(500) NULL;
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposedAt') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposedAt datetime2 NULL;
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposalDecision') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposalDecision nvarchar(20) NULL;
IF COL_LENGTH('dbo.PreOrderReservation', 'ProposalDecidedAt') IS NULL
    ALTER TABLE dbo.PreOrderReservation ADD ProposalDecidedAt datetime2 NULL;
