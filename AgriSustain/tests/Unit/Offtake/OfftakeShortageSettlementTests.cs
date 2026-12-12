using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.Offtake;

[Trait("UseCase", "UC-WB-07")]
public sealed class OfftakeShortageSettlementTests
{
    [Theory]
    [InlineData("open-dispute")]
    [InlineData("pending-inspection")]
    [InlineData("old-version")]
    [InlineData("zero-accepted")]
    [InlineData("fully-delivered")]
    public async Task ShortageSettlement_RejectsUnfinishedInspectionOrInvalidCurrentMilestone(string scenario)
    {
        var (store, milestone) = Arrange();
        switch (scenario) {
            case "open-dispute": store.OpenDeliveryDispute = true; break;
            case "pending-inspection": milestone.Shipments.Single().ReceivedAt = null; break;
            case "old-version": milestone.ContractVersion.VersionNo = 2; break;
            case "zero-accepted": milestone.AcceptedQuantity = 0; break;
            case "fully-delivered": milestone.AcceptedQuantity = 10; break;
        }
        var result = await store.Service().SettleShortageAsync(10, 8, new("Chốt theo lượng thực tế.", 20, true), default);
        Assert.Equal(409, result.StatusCode);
        Assert.Equal("PartiallyShipped", milestone.FulfillmentStatus);
        Assert.Empty(milestone.Invoices);
        Assert.DoesNotContain(store.DeliveryProposalAudits, a => a.Action == OfftakeContractRules.ShortageSettledAction);
        Assert.Equal(0, store.Commits);
    }

    [Fact]
    public async Task ShortageSettlement_InvoicesAcceptedQuantityAndReplaysWithoutDuplicateWrites()
    {
        var (store, milestone) = Arrange();
        var service = store.Service();
        var request = new AgriSustain.Application.DTOs.Offtake.OfftakeShortageSettlementRequest("Hai bên chốt theo thực tế.", 20, true);
        var settled = await service.SettleShortageAsync(10, 8, request, default);
        Assert.True(settled.Success, settled.Message);
        var invoice = Assert.Single(milestone.Invoices);
        Assert.Equal(80000m, invoice.TotalAmount);
        Assert.Equal(8m, Assert.Single(invoice.InvoiceLines).Quantity);
        Assert.Equal(10m, milestone.DeliveryQuantity);
        Assert.Equal("Delivered", milestone.FulfillmentStatus);
        Assert.Single(store.DeliveryProposalAudits, a => a.Action == OfftakeContractRules.ShortageSettledAction);
        Assert.Equal(1, store.Commits);
        Assert.True((await service.SettleShortageAsync(10, 8, request, default)).Success);
        Assert.Equal(409, (await service.SettleShortageAsync(10, 8, request with { Reason = "Gửi lại." }, default)).StatusCode);
        Assert.Single(milestone.Invoices);
        Assert.Single(store.DeliveryProposalAudits, a => a.Action == OfftakeContractRules.ShortageSettledAction);
        Assert.Equal(1, store.Commits);
    }

    private static (OfftakeTestStore, ContractMilestone) Arrange()
    {
        var store = new OfftakeTestStore();
        var contract = new B2bcontract { Status = "Active", CurrentVersionNo = 1,
            FarmerProfile = new FarmerProfile { UserId = 7 }, ContractNumber = "OFTC-UNIT" };
        var version = new ContractVersion { VersionNo = 1, B2bcontract = contract };
        var line = new ContractLine { ContractLineId = 40, CommittedQuantity = 10,
            AgreedPrice = 10000, PriceType = "Fixed", ContractVersion = version };
        var milestone = new ContractMilestone { ContractMilestoneId = 8, ContractVersion = version,
            B2bcontract = contract, ContractLine = line, ContractLineId = 40,
            MilestoneType = "DeliveryAndPayment", FulfillmentStatus = "PartiallyShipped",
            DeliveryQuantity = 10, DeliveredQuantity = 8, AcceptedQuantity = 8, Amount = 100000,
            PaymentStatus = "Unpaid", DueDate = new(2026, 12, 20) };
        milestone.Shipments.Add(new Shipment { ReceivedAt = new DateTime(2026,11,9),
            ShipmentItems = [new ShipmentItem { ShipmentItemId = 31, ShippedQuantity = 8,
                ReceivedQuantity = 8, AcceptedQuantity = 8, ReconciliationStatus = "Accepted",
                OrderItemBatchAllocation = new OrderItemBatchAllocation {
                    OrderItem = new OrderItem { ContractLineId = 40, UnitPriceSnapshot = 10000 }
                } }] });
        contract.ContractVersions.Add(version);
        contract.ContractLines.Add(line);
        contract.ContractMilestones.Add(milestone);
        store.Add(contract);
        store.SettlementMilestone = milestone;
        store.DeliveryProposalAudits.Add(new AuditLog {
            AuditLogId = 20, Action = "ShortageProposal", Reason = "Thiếu sản lượng",
            NewValue = "{\"input\":{\"milestoneId\":8,\"quantity\":8}}"
        });
        store.DeliveryProposalAudits.Add(new AuditLog {
            AuditLogId = 30, Action = "ScheduleDecision",
            NewValue = "{\"requestId\":20,\"approve\":true,\"reason\":\"Đồng ý\"}"
        });
        return (store, milestone);
    }
}
