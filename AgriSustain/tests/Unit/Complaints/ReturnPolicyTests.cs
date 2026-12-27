using AgriSustain.Application.DTOs.Complaints;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Complaints;
using AgriSustain.Application.Validators;
using AgriSustain.Application.Validators.Complaints;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgriSustain.UnitTests.Complaints;

/// <summary>
/// Return / refund policy for retail orders (_diagrams/Return-Policy/Chinh-sach-tra-hang-hoan-tien.md):
/// configurable windows, requested quantities and the farm accepting a refund without return.
/// </summary>
[Trait("Feature", "ReturnPolicy")]
public sealed class ReturnPolicyTests
{
    private const long SupportId = 90;
    private const long FinanceId = 91;
    private const long BuyerId = 10;
    private const long FarmerUserId = 20;
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 2, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(T0);
    private readonly ComplaintResolutionServiceTests.ComplaintStore _store = new();

    private ComplaintResolutionService Service() => new(
        _store, new SupportActor(), new ResolveComplaintRequestValidator(),
        new RequestComplaintInfoRequestValidator(), _clock);

    /// <summary>
    /// Seller order 3 (200 000 ₫): spinach 10 kg = 150 000 ₫ and tomato 5 kg = 50 000 ₫, paid 300 000 ₫ with
    /// another farm's part. The farm has an open 48-hour request created by the complaint.
    /// </summary>
    private DisputeTicket Ticket(string? description)
    {
        var order = new Order
        {
            OrderId = 1, OrderCode = "ORD-1", BuyerUserId = BuyerId, OrderStatus = "Delivered",
            TotalAmount = 300_000m, FinalAmount = 300_000m
        };
        order.PaymentTransactions.Add(new PaymentTransaction
        {
            PaymentTransactionId = 5, Amount = 300_000m, PaymentStatus = "Success"
        });
        var seller = new SellerOrder
        {
            SellerOrderId = 3, SellerOrderCode = "SO-3", Status = "Delivered", Subtotal = 200_000m,
            FinalAmount = 200_000m, Order = order,
            FarmerProfile = new FarmerProfile { UserId = FarmerUserId, VerificationStatus = "Approved" }
        };
        seller.OrderItems.Add(new OrderItem
        {
            OrderItemId = 31, ProductNameSnapshot = "Cải bó xôi", Quantity = 10m, UnitSnapshot = "kg",
            UnitPriceSnapshot = 15_000m, SubTotal = 150_000m, SellerOrder = seller
        });
        seller.OrderItems.Add(new OrderItem
        {
            OrderItemId = 32, ProductNameSnapshot = "Cà chua", Quantity = 5m, UnitSnapshot = "kg",
            UnitPriceSnapshot = 10_000m, SubTotal = 50_000m, SellerOrder = seller
        });
        order.SellerOrders.Add(seller);
        order.SellerOrders.Add(new SellerOrder
        {
            SellerOrderId = 4, SellerOrderCode = "SO-4", Status = "Delivered", FinalAmount = 100_000m,
            Order = order
        });
        var ticket = new DisputeTicket
        {
            DisputeTicketId = 7, SubmittedByUserId = BuyerId, DisputeReason = "Damaged",
            TicketStatus = DisputeTicket.StatusOpen, SellerOrder = seller, SellerOrderId = 3,
            Description = description
        };
        ticket.RequestFarmerExplanation(FarmerUserId, T0.UtcDateTime, TimeSpan.FromHours(48));
        _store.Ticket = ticket;
        return ticket;
    }

    private static string Describe(DisputeTicket ticket, params (long Id, decimal Quantity)[] lines) =>
        OrderFeedbackRules.DescribeComplaint(
            lines.Select(line => (ticket.SellerOrder!.OrderItems.Single(item => item.OrderItemId == line.Id),
                line.Quantity)),
            "Rau bị dập, có video mở hộp.");

    private static ReturnPolicyRules Policy(params (string Key, string Value)[] settings) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(pair => pair.Key, pair => (string?)pair.Value))
            .Build());

    // ---------- Configuration ----------

    [Fact(DisplayName = "[RET-10] Without configuration the windows are 48 hours")]
    public void Policy_NoConfiguration_Defaults()
    {
        var policy = new ReturnPolicyRules();

        Assert.Equal(48, policy.RequestWindowHours);
        Assert.Equal(48, policy.FarmerResponseHours);
        Assert.Equal(TimeSpan.FromHours(48), policy.FarmerResponseWindow);
    }

    [Theory(DisplayName = "[RET-11] Configured windows are read and clamped to their bounds")]
    [InlineData("24", "12", 24, 12)]
    [InlineData("0", "0", 1, 1)]
    [InlineData("1000", "500", 720, 168)]
    public void Policy_Configured_ReadAndClamped(string request, string farmer, int expectedRequest,
        int expectedFarmer)
    {
        var policy = Policy(("Orders:Returns:RequestWindowHours", request),
            ("Orders:Returns:FarmerResponseHours", farmer));

        Assert.Equal(expectedRequest, policy.RequestWindowHours);
        Assert.Equal(expectedFarmer, policy.FarmerResponseHours);
    }

    // ---------- Request window ----------

    [Theory(DisplayName = "[RET-12] The complaint window follows the configured hours")]
    [InlineData(24, 23.9, true)]
    [InlineData(24, 24, true)]
    [InlineData(24, 24.1, false)]
    [InlineData(72, 71, true)]
    public void CanComplain_ConfiguredWindow(int windowHours, double hoursAfterDelivery, bool expected)
    {
        var ticket = Ticket(null);
        var seller = ticket.SellerOrder!;
        seller.DeliveredAt = T0.UtcDateTime;
        seller.DisputeTickets.Clear();
        var item = seller.OrderItems.First();

        bool allowed = OrderFeedbackRules.CanComplain(
            seller.Order, item, T0.UtcDateTime.AddHours(hoursAfterDelivery), windowHours);

        Assert.Equal(expected, allowed);
    }

    // ---------- Requested lines ----------

    [Fact(DisplayName = "[RET-13] Requested quantities are read back from the complaint description")]
    public void RequestedRefundLines_ReadsQuantities()
    {
        var ticket = Ticket(null);
        ticket.Description = Describe(ticket, (31, 4m), (32, 2.5m));

        var lines = OrderFeedbackRules.RequestedRefundLines(ticket, ticket.SellerOrder!);

        Assert.Equal([(31L, 4m), (32L, 2.5m)], lines);
        Assert.Contains("Cải bó xôi [yêu cầu hoàn 4/10 kg]", ticket.Description);
    }

    [Fact(DisplayName = "[RET-14] Lines without a quantity marker and legacy complaints mean the whole quantity")]
    public void RequestedRefundLines_LegacyFormats_WholeQuantity()
    {
        var ticket = Ticket("Sản phẩm khiếu nại (dòng hàng #32): Cà chua\n\nDập.");
        var legacy = Ticket("Hàng bị hỏng hết.");

        Assert.Equal([(32L, 5m)], OrderFeedbackRules.RequestedRefundLines(ticket, ticket.SellerOrder!));
        Assert.Equal([(31L, 10m), (32L, 5m)],
            OrderFeedbackRules.RequestedRefundLines(legacy, legacy.SellerOrder!));
    }

    [Fact(DisplayName = "[RET-15] A quantity above the delivered quantity is capped; unknown lines are ignored")]
    public void RequestedRefundLines_CapsAndIgnoresUnknownLines()
    {
        var ticket = Ticket("Sản phẩm khiếu nại (dòng hàng #31): Cải [yêu cầu hoàn 99/10 kg]\n"
            + "Sản phẩm khiếu nại (dòng hàng #99): Lạ [yêu cầu hoàn 1/1 kg]\n\nMô tả.");

        Assert.Equal([(31L, 10m)], OrderFeedbackRules.RequestedRefundLines(ticket, ticket.SellerOrder!));
    }

    [Fact(DisplayName = "[RET-16] A product name with brackets does not break the quantity marker")]
    public void RequestedRefundLines_NameWithBrackets()
    {
        var ticket = Ticket(null);
        ticket.SellerOrder!.OrderItems.First().ProductNameSnapshot = "Cải (loại 1) [VietGAP]";
        ticket.Description = Describe(ticket, (31, 3m));

        Assert.Equal([(31L, 3m)], OrderFeedbackRules.RequestedRefundLines(ticket, ticket.SellerOrder));
    }

    [Fact(DisplayName = "[RET-17] Requested refund amount: paid value of the quantities, or the seller order total")]
    public void RequestedRefundAmount_PartialOrWhole()
    {
        var partial = Ticket(null);
        partial.Description = Describe(partial, (31, 4m));
        var whole = Ticket(null);
        whole.Description = Describe(whole, (31, 10m), (32, 5m));

        Assert.Equal(60_000m, ReturnPolicyRules.RequestedRefundAmount(partial));
        Assert.Equal(200_000m, ReturnPolicyRules.RequestedRefundAmount(whole));
    }

    // ---------- Validation ----------

    [Theory(DisplayName = "[RET-18] Quantities: optional, one positive value per line, at most 3 decimals")]
    [InlineData(new[] { 1.5 }, true)]
    [InlineData(new double[0], true)]
    [InlineData(new[] { 1.0, 2.0 }, false)]
    [InlineData(new[] { 0.0 }, false)]
    [InlineData(new[] { 0.0005 }, false)]
    public void Validator_Quantities(double[] quantities, bool expected)
    {
        var request = new AgriSustain.Application.DTOs.Orders.ComplaintSubmission(
            [11], "Damaged", "Dập", quantities.Select(value => (decimal)value).ToList());

        Assert.Equal(expected, OrderFeedbackValidator.IsValid(request));
    }

    // ---------- Farm accepts ----------

    [Fact(DisplayName = "[RET-19] Farm accepts part of the order: partial refund request for Finance, no return")]
    public async Task AcceptByFarmer_PartialRequest_CreatesPartialRefund()
    {
        var ticket = Ticket(null);
        ticket.Description = Describe(ticket, (31, 4m));

        var result = await Service().AcceptByFarmerAsync(7, FarmerUserId, " Xin lỗi quý khách ", default);

        Assert.True(result.IsSuccess);
        var refund = Assert.Single(_store.Refunds);
        Assert.Equal(60_000m, refund.Amount);                         // 4 of 10 kg × 150 000 ₫
        Assert.Equal(RefundTransaction.StatusPending, refund.RefundStatus);
        Assert.Equal(SupportId, refund.ProcessedByUserId);
        Assert.Equal(DisputeTicket.StatusRefundPending, ticket.TicketStatus);
        Assert.Equal(ComplaintParties.Seller, ticket.FaultParty);
        Assert.Contains("Xin lỗi quý khách", ticket.ResolutionNotes);
        Assert.Equal("RefundPending", ticket.SellerOrder!.Status);
        Assert.Equal("Responded", Assert.Single(ticket.DisputeEvidenceRequests).RequestStatus);
        var audit = Assert.Single(_store.Audits);
        Assert.Equal(("FarmerAcceptReturn", (long?)FarmerUserId), (audit.Action, audit.PerformedByUserId));
        Assert.Contains(_store.Notifications, n => n.UserId == FinanceId);
        Assert.Contains(_store.Notifications, n => n.UserId == BuyerId);
        Assert.Equal(0, _store.Saves);                                // the farmer service commits
    }

    [Fact(DisplayName = "[RET-20] Farm accepts a whole-order request: full refund of the seller order")]
    public async Task AcceptByFarmer_WholeOrder_CreatesFullRefund()
    {
        var ticket = Ticket(null);
        ticket.Description = Describe(ticket, (31, 10m), (32, 5m));

        var result = await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200_000m, Assert.Single(_store.Refunds).Amount);
    }

    [Fact(DisplayName = "[RET-21] Another farm cannot accept the complaint")]
    public async Task AcceptByFarmer_OtherFarm_NotFound()
    {
        Ticket(null);

        var result = await Service().AcceptByFarmerAsync(7, 999, null, default);

        Assert.Equal("COMPLAINT_NOT_FOUND", result.Error?.Code);
        Assert.Empty(_store.Refunds);
    }

    [Fact(DisplayName = "[RET-22] After the farm's deadline it can no longer accept (timeout job decides)")]
    public async Task AcceptByFarmer_AfterDeadline_Closed()
    {
        var ticket = Ticket(null);
        _clock.Advance(TimeSpan.FromHours(48).Add(TimeSpan.FromSeconds(1)));

        var result = await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default);

        Assert.Equal("FARMER_RESPONSE_CLOSED", result.Error?.Code);
        Assert.Equal(DisputeTicket.StatusWaitingInfo, ticket.TicketStatus);
        Assert.Empty(_store.Refunds);
    }

    [Fact(DisplayName = "[RET-23] A complaint already decided cannot be accepted again")]
    public async Task AcceptByFarmer_AlreadyDecided_Conflict()
    {
        Ticket(null);
        Assert.True((await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default)).IsSuccess);

        var again = await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default);

        Assert.Equal("COMPLAINT_ALREADY_DECIDED", again.Error?.Code);
        Assert.Single(_store.Refunds);
    }

    [Fact(DisplayName = "[RET-24] Without an active Customer Support user the refund is not created")]
    public async Task AcceptByFarmer_NoSupportStaff_Refused()
    {
        var ticket = Ticket(null);
        _store.HasActiveSupport = false;

        var result = await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default);

        Assert.Equal("NO_SUPPORT_STAFF", result.Error?.Code);
        Assert.True(ticket.DisputeEvidenceRequests.Single().IsOpenFor(FarmerUserId));
    }

    [Fact(DisplayName = "[RET-25] No captured payment: the error is returned and nothing is refunded")]
    public async Task AcceptByFarmer_NoPayment_Error()
    {
        var ticket = Ticket(null);
        ticket.SellerOrder!.Order.PaymentTransactions.Single().PaymentStatus = "Failed";

        var result = await Service().AcceptByFarmerAsync(7, FarmerUserId, null, default);

        Assert.Equal("NO_REFUNDABLE_PAYMENT", result.Error?.Code);
        Assert.Empty(_store.Refunds);
    }

    private sealed class SupportActor : IActorContext
    {
        public long UserId => SupportId;
    }
}
