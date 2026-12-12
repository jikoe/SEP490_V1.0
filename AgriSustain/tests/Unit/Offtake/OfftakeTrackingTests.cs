using System.Text.Json;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.Offtake;

[Trait("UseCase", "UC-WB-07")]
public sealed class OfftakeTrackingTests
{
    [Fact(DisplayName = "[UC-WB-07 #001] List the buyer's contracts with requested filters")]
    public async Task ContractsPassBuyerAndFiltersToRepository()
    {
        var row = new OfftakeTrackingRow { Id = 10, Code = "OFTC-10", Status = "PendingApproval" };
        var store = new OfftakeTestStore { TrackingPage = new([row], 21, 2, 10, [new("PendingApproval", 21)]) };
        var query = new OfftakeTrackingQuery("Farm", "PendingApproval", "Rice", Page: 2);

        var result = await store.Service().TrackAsync(false, query, default);

        Assert.Equal((store.UserId, false, query), store.TrackCall!.Value);
        Assert.True(result.Success);
        Assert.Equal(row, Assert.Single(result.Data!.Items));
        Assert.Equal(21, result.Data.Total);
        Assert.Equal(21, Assert.Single(result.Data.StatusCounts).Count);
    }

    [Fact(DisplayName = "[UC-WB-07 #002] List the buyer's B2B orders with current status")]
    public async Task OrdersPassBuyerAndOrderModeToRepository()
    {
        var row = new OfftakeTrackingRow { Id = 21, Code = "B2B-21", Status = "Shipping" };
        var store = new OfftakeTestStore { TrackingPage = new([row], 1, 1, 10, []) };
        var query = new OfftakeTrackingQuery();

        var result = await store.Service().TrackAsync(true, query, default);

        Assert.Equal((store.UserId, true, query), store.TrackCall!.Value);
        Assert.True(result.Success);
        Assert.Equal(row, Assert.Single(result.Data!.Items));
    }

    [Fact(DisplayName = "[UC-WB-07 #003] Return an empty page when the buyer has no matching records")]
    public async Task EmptyTrackingReturnsSuccessfulEmptyPage()
    {
        var store = new OfftakeTestStore();

        var result = await store.Service().TrackAsync(false, new(), default);

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Items);
        Assert.Equal(0, result.Data.Total);
    }

    [Fact(DisplayName = "[UC-WB-07 #004] Accept page 1000000 and size 100")]
    public async Task TrackingAcceptsMaximumPagination()
    {
        var store = new OfftakeTestStore();
        var query = new OfftakeTrackingQuery(Page: 1000000, PageSize: 100);

        var result = await store.Service().TrackAsync(false, query, default);

        Assert.True(result.Success);
        Assert.Equal((store.UserId, false, query), store.TrackCall!.Value);
    }

    [Fact(DisplayName = "[UC-WB-07 #005] Reject pagination outside the limits before reading")]
    public async Task InvalidPaginationDoesNotQueryRepository()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();

        Assert.Equal(400, (await service.TrackAsync(false, new(Page: 0), default)).StatusCode);
        Assert.Equal(400, (await service.TrackAsync(false, new(Page: 1000001), default)).StatusCode);
        Assert.Equal(400, (await service.TrackAsync(false, new(PageSize: 101), default)).StatusCode);
        Assert.Null(store.TrackCall);
    }

    [Fact(DisplayName = "[UC-WB-07 #006] Reject a reversed date filter before reading")]
    public async Task ReversedDatesDoNotQueryRepository()
    {
        var store = new OfftakeTestStore();
        var query = new OfftakeTrackingQuery(From: new DateOnly(2026, 11, 10), To: new DateOnly(2026, 11, 9));

        var result = await store.Service().TrackAsync(true, query, default);

        Assert.Equal(400, result.StatusCode);
        Assert.Null(store.TrackCall);
    }

    [Fact(DisplayName = "[UC-WB-07 #007] Return contract milestones and invoices through the buyer's read path")]
    public async Task ContractDetailReturnsMilestonesAndInvoices()
    {
        var milestone = new OfftakeDelivery("First delivery", new DateOnly(2026, 11, 20), 10, 4, 3, "Shipping", "Unpaid");
        var invoice = new OfftakeInvoice("INV-10", new DateTime(2026, 11, 9), null, 100000, "Unpaid");
        var store = new OfftakeTestStore
        {
            TrackingDetail = new("OFTC-10", "InExecution", "Farm", 1, null, null, null, null, null,
                [], [milestone], [], [invoice], [])
        };

        var result = await store.Service().DetailAsync(false, 10, default);

        Assert.Equal((store.UserId, false, 10L), store.DetailCall!.Value);
        Assert.True(result.Success);
        Assert.Equal(milestone, Assert.Single(result.Data!.Milestones));
        Assert.Equal(invoice, Assert.Single(result.Data.Invoices));
        Assert.Equal(0, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-07 #008] Return order shipment information through the buyer's read path")]
    public async Task OrderDetailReturnsShipments()
    {
        var shipment = new OfftakeShipment("SHIP-21", null, new DateTime(2026, 11, 9), null, "Shipping");
        var store = new OfftakeTestStore
        {
            TrackingDetail = new("B2B-21", "Shipping", "Farm", null, null, null, null, null, null,
                [], [], [shipment], [], [])
        };

        var result = await store.Service().DetailAsync(true, 21, default);

        Assert.Equal((store.UserId, true, 21L), store.DetailCall!.Value);
        Assert.True(result.Success);
        Assert.Equal(shipment, Assert.Single(result.Data!.Shipments));
        Assert.Equal(0, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-07 #009] Return MSG54 when the buyer-scoped detail is unavailable")]
    public async Task UnavailableDetailReturnsNotFound()
    {
        var store = new OfftakeTestStore();

        var result = await store.Service().DetailAsync(false, 99, default);

        Assert.Equal((store.UserId, false, 99L), store.DetailCall!.Value);
        Assert.Equal(404, result.StatusCode);
        Assert.StartsWith("MSG54", result.Message);
        Assert.Null(result.Data);
    }

    [Theory(DisplayName = "[UC-WB-07 #010] Return 404 for an invalid ID without reading")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonPositiveIdDoesNotQueryRepository(bool orders)
    {
        var store = new OfftakeTestStore();

        var result = await store.Service().DetailAsync(orders, 0, default);

        Assert.Equal(404, result.StatusCode);
        Assert.Null(store.DetailCall);
    }

    [Fact(DisplayName = "[UC-WB-07 #011] Reject shortage settlement with blank reason before accessing repository")]
    public async Task ShortageSettlementRequiresReason()
    {
        var store = new OfftakeTestStore();

        var result = await store.Service().SettleShortageAsync(10, 8, new("   "), default);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(0, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-07 #012] Return 404 when settling shortage on an unavailable contract")]
    public async Task ShortageSettlementReturnsNotFoundWhenContractMissing()
    {
        var store = new OfftakeTestStore();

        var result = await store.Service().SettleShortageAsync(10, 8, new("Hai bên đã đền bù bên ngoài."), default);

        Assert.Equal(404, result.StatusCode);
        Assert.StartsWith("MSG54", result.Message);
    }

    [Theory]
    [InlineData(false, 8, false, false, true)]
    [InlineData(true, 7, false, false, true)]
    [InlineData(true, 8, true, false, true)]
    [InlineData(true, 8, false, true, true)]
    [InlineData(true, 8, false, false, false)]
    public async Task ShortageSettlementRequiresCurrentApprovalAndCompletedInspection(
        bool approved, int accepted, bool disputed, bool replaced, bool outsideConfirmed)
    {
        var store = ShortageStore(accepted, approved);
        store.OpenDeliveryDispute = disputed;
        if (replaced)
            store.DeliveryProposalAudits.Add(ShortageProposal(21, 9));

        var result = await store.Service().SettleShortageAsync(10, 8,
            new("Đã thống nhất cách xử lý phần thiếu.", 20, outsideConfirmed), default);

        Assert.False(result.Success);
        Assert.Equal(0, store.Commits);
        Assert.Empty(store.SettlementMilestone!.Invoices);
        Assert.Equal("PartiallyShipped", store.SettlementMilestone.FulfillmentStatus);
    }

    [Fact]
    public async Task ApprovedShortageSettlesAndInvoicesAcceptedQuantityOnce()
    {
        var store = ShortageStore(8, approved: true);
        var service = store.Service();
        var request = new OfftakeShortageSettlementRequest("Đã thống nhất cách xử lý phần thiếu.", 20, true);

        Assert.True((await service.SettleShortageAsync(10, 8, request, default)).Success);
        Assert.True((await service.SettleShortageAsync(10, 8, request, default)).Success);

        var invoice = Assert.Single(store.SettlementMilestone!.Invoices);
        Assert.Equal(8m, Assert.Single(invoice.InvoiceLines).Quantity);
        Assert.Equal(80000m, invoice.TotalAmount);
        Assert.Equal(10m, store.SettlementMilestone.DeliveryQuantity);
        Assert.Equal(1, store.Commits);
        Assert.Single(store.DeliveryProposalAudits.Where(x => x.Action == "ShortageSettled"));
        Assert.Equal(4, store.Notices.Count);
    }

    private static OfftakeTestStore ShortageStore(decimal accepted, bool approved)
    {
        var now = new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc);
        var contract = new B2bcontract
        {
            B2bcontractId = 10, ContractNumber = "OFTC-10", Status = "Active", CurrentVersionNo = 1,
            FarmerProfile = new FarmerProfile { UserId = 7 }
        };
        var version = new ContractVersion { VersionNo = 1, B2bcontract = contract };
        contract.ContractVersions.Add(version);
        version.ContractLines.Add(new ContractLine { ContractLineId = 1, PriceType = "Fixed", AgreedPrice = 10000 });
        var milestone = new ContractMilestone
        {
            ContractMilestoneId = 8, ContractVersion = version, ContractLineId = 1,
            MilestoneType = "DeliveryAndPayment", DueDate = new DateOnly(2026, 11, 10),
            DeliveryQuantity = 10, DeliveredQuantity = 8, AcceptedQuantity = accepted,
            FulfillmentStatus = "PartiallyShipped", PaymentStatus = "Unpaid"
        };
        version.ContractMilestones.Add(milestone);
        milestone.Shipments.Add(new Shipment
        {
            ShippedAt = now.AddDays(-1), ReceivedAt = now,
            ShipmentItems =
            [
                new ShipmentItem
                {
                    ShipmentItemId = 1, AcceptedQuantity = accepted, ReconciliationStatus = "Accepted",
                    OrderItemBatchAllocation = new OrderItemBatchAllocation
                    {
                        OrderItem = new OrderItem { ContractLineId = 1, UnitPriceSnapshot = 10000 }
                    }
                }
            ]
        });
        var store = new OfftakeTestStore { SettlementMilestone = milestone };
        store.Add(contract);
        store.DeliveryProposalAudits.Add(ShortageProposal(20, 8));
        store.DeliveryProposalAudits.Add(new AuditLog
        {
            AuditLogId = 30, Action = "ScheduleDecision",
            NewValue = JsonSerializer.Serialize(new { RequestId = 20, Approve = approved, Reason = "Quyết định" })
        });
        return store;
    }

    private static AuditLog ShortageProposal(long id, decimal quantity) => new()
    {
        AuditLogId = id, Action = "ShortageProposal", Reason = "Thiếu sản lượng",
        NewValue = JsonSerializer.Serialize(new { Input = new { MilestoneId = 8, Quantity = quantity } })
    };

    [Fact(DisplayName = "[UC-WB-07 #013] CompletionBlocker allows short delivery only when ShortageSettled is recorded")]
    public void CompletionBlockerAllowsShortageSettledMilestone()
    {
        var now = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var line = new ContractLine
        {
            ContractLineId = 1,
            ProductId = 1,
            CommittedQuantity = 60,
            UnitSnapshot = "kg",
            PriceType = "Fixed",
            AgreedPrice = 10000m,
        };
        var milestone = new ContractMilestone
        {
            ContractMilestoneId = 8,
            B2bcontractId = 6,
            ContractLineId = 1,
            ContractVersionId = 8,
            MilestoneTitle = "Giao hàng theo đề xuất",
            MilestoneType = "DeliveryAndPayment",
            DueDate = new DateOnly(2026, 12, 20),
            DeliveryQuantity = 60,
            DeliveredQuantity = 50,
            AcceptedQuantity = 50,
            FulfillmentStatus = "Delivered",
            PaymentStatus = "Paid",
            Amount = 500000m,
            PaidAmount = 500000m,
        };
        milestone.Invoices.Add(new Invoice
        {
            InvoiceId = 1,
            ContractMilestoneId = 8,
            InvoiceNumber = "OFT-INV-8",
            TotalAmount = 500000m,
            InvoiceStatus = "Paid",
            IssuedAt = now,
        });
        var shipmentItem = new ShipmentItem
        {
            ShipmentItemId = 6,
            ShippedQuantity = 50,
            ReceivedQuantity = 50,
            AcceptedQuantity = 50,
            ReconciliationStatus = "Accepted",
        };
        milestone.Shipments.Add(new Shipment
        {
            ShipmentId = 6,
            ContractMilestoneId = 8,
            ShippedAt = now.AddDays(-1),
            ReceivedAt = now,
            ShipmentItems = [shipmentItem],
        });
        var version = new ContractVersion
        {
            ContractVersionId = 8,
            B2bcontractId = 6,
            VersionNo = 1,
            TermsAndConditions = "Điều 1",
            VersionStatus = "Signed",
            ContractLines = [line],
            ContractMilestones = [milestone],
        };
        var contract = new B2bcontract
        {
            B2bcontractId = 6,
            ContractNumber = "OFTC-TEST-6",
            Status = "Active",
            CurrentVersionNo = 1,
            DepositAmount = 0m,
            ContractVersions = [version],
            PaymentTransactions =
            [
                new PaymentTransaction
                {
                    PaymentTransactionId = 1,
                    B2bcontractId = 6,
                    Amount = 500000m,
                    PaymentStatus = "Success",
                    PaidAt = now,
                    PaymentPurpose = "ContractPayment",
                },
            ],
        };

        var blocked = OfftakeContractRules.CompletionBlocker(new OfftakeContext
        {
            Contract = contract,
            Seasons = [],
            Batches = [],
            OtherCommitments = [],
            Payouts = [],
            Disputes = [],
            Refunds = [],
            Reviewers = [],
            History = [],
        });
        Assert.Equal("MSG-OC-02", blocked);

        var allowed = OfftakeContractRules.CompletionBlocker(new OfftakeContext
        {
            Contract = contract,
            Seasons = [],
            Batches = [],
            OtherCommitments = [],
            Payouts = [],
            Disputes = [],
            Refunds = [],
            Reviewers = [],
            History =
            [
                new AuditLog
                {
                    EntityType = "FarmerOfftakeContract",
                    EntityId = 6,
                    Action = OfftakeContractRules.ShortageSettledAction,
                    NewValue = JsonSerializer.Serialize(new { milestoneId = 8L, accepted = 50m, committed = 60m }),
                    Reason = "Đã đền bù bên ngoài",
                    OccurredAt = now,
                },
            ],
        });
        Assert.Null(allowed);
    }
}
