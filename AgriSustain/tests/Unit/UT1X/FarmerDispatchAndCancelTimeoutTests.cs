using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Xunit;
using Outcome = AgriSustain.Application.Services.OrderFulfillmentService.DeadlineOutcome;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>
/// GBR-39: a confirmed retail order that does not leave the farm in time is cancelled and refunded.
/// BR-CN-02: a cancellation request the farm does not answer in time is approved by the system.
/// </summary>
[Trait("UseCase", "UC-FAR-06")]
public sealed class FarmerDispatchAndCancelTimeoutTests
{
    /// <summary>A paid retail order the farm confirmed <paramref name="hours"/> hours ago.</summary>
    private static CommerceFixture ConfirmedHoursAgo(double hours, string status = "Confirmed")
    {
        var f = new CommerceFixture();
        var payment = f.Seller.Order.PaymentTransactions.Single();
        payment.PaymentTransactionId = 1;
        payment.PaidAt = f.Clock.Now.UtcDateTime.AddHours(-hours - 1);
        payment.RequestedAt = payment.PaidAt.Value.AddMinutes(-5);
        f.Seller.Status = status;
        f.Seller.OrderStatusHistories.Add(new OrderStatusHistory
        {
            ChangedByUserId = 101, OldStatus = "Pending", NewStatus = "Confirmed",
            Reason = "confirm", OccurredAt = f.Clock.Now.UtcDateTime.AddHours(-hours)
        });
        return f;
    }

    /// <summary>A confirmed order whose customer asked to cancel <paramref name="hours"/> hours ago.</summary>
    private static CommerceFixture CancelRequestedHoursAgo(double hours)
    {
        var f = ConfirmedHoursAgo(hours + 1);
        f.Seller.CancelRequestStatus = SellerOrder.CancelRequested;
        f.Seller.CancelRequestReason = "Đặt nhầm số lượng";
        f.Seller.CancelRequestedAt = f.Clock.Now.UtcDateTime.AddHours(-hours);
        return f;
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-101")]
    public void DispatchDeadline_Is48HoursAfterConfirmation()
    {
        var f = ConfirmedHoursAgo(10);
        var rules = new FulfillmentRules(f.Clock);
        Assert.Equal(f.Clock.Now.UtcDateTime.AddHours(38), rules.DispatchDeadline(f.Seller));
        Assert.Null(rules.ConfirmDeadline(f.Seller));
    }

    [Theory, Trait("CaseId", "UT-FAR-06-DL-102")]
    [InlineData("shipping")]
    [InlineData("preorder")]
    [InlineData("contract")]
    [InlineData("pending")]
    public async Task OrderWithoutDispatchDeadline_IsLeftUnchanged(string kind)
    {
        var f = ConfirmedHoursAgo(60);
        switch (kind)
        {
            case "shipping": f.Seller.Status = "Shipping"; break;
            case "preorder": f.Seller.Order.IsPreOrder = true; break;
            case "contract": f.Seller.B2bcontractId = 9; break;
            case "pending": f.Seller.Status = "Pending"; break;
        }
        string status = f.Seller.Status;

        Assert.Equal(Outcome.None, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));
        Assert.Equal(status, f.Seller.Status);
        Assert.Empty(f.Orders.SavedRefunds);
        Assert.Equal(0, f.Work.Commits);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-103")]
    public async Task InsideReminderWindow_RemindsFarmOnce()
    {
        var f = ConfirmedHoursAgo(40, "ReadyToShip");

        Assert.Equal(Outcome.Reminded, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));
        Assert.Equal(Outcome.None, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));

        Assert.Equal("ReadyToShip", f.Seller.Status);
        Assert.Equal(2, f.Orders.SavedNotifications.Count);
        Assert.All(f.Orders.SavedNotifications, n => Assert.Equal(101, n.UserId));
        Assert.Contains("chưa giao", f.Orders.SavedNotifications[0].Content);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-104")]
    public async Task PastDispatchDeadline_CancelsAndCreatesFullRefund_Once()
    {
        var f = ConfirmedHoursAgo(48);

        Assert.Equal(Outcome.Cancelled, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));
        Assert.Equal(Outcome.None, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));

        Assert.Equal("Cancelled", f.Seller.Status);
        Assert.Equal(0, f.Batch.ReservedQuantity);
        Assert.Equal(1, f.Orders.ReleasedHolds);
        var refund = Assert.Single(f.Orders.SavedRefunds);
        Assert.Equal(150000, refund.Amount);
        Assert.Equal(OrderFulfillmentService.DispatchDeadlineReason(48), refund.Reason);
        var history = f.Seller.OrderStatusHistories.Last();
        Assert.Null(history.ChangedByUserId);
        Assert.Equal("Cancelled", history.NewStatus);
        Assert.Equal("dispatch-deadline:501", Assert.Single(f.Orders.Audits).TraceId);
        Assert.Single(f.Orders.Notifications, n => n.UserId == 102);
        Assert.Equal(1, f.Work.Commits);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-105")]
    public async Task PastDispatchDeadline_ApprovesPendingCancelRequest()
    {
        var f = ConfirmedHoursAgo(50);
        f.Seller.CancelRequestStatus = SellerOrder.CancelRequested;
        f.Seller.CancelRequestedAt = f.Clock.Now.UtcDateTime.AddHours(-1);

        Assert.Equal(Outcome.Cancelled, await f.OrderService.EnforceDispatchDeadlineAsync(501, default));
        Assert.Equal(SellerOrder.CancelApproved, f.Seller.CancelRequestStatus);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-106")]
    public async Task ConfiguredDispatchHours_AreUsed()
    {
        var f = ConfirmedHoursAgo(25);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Orders:FarmerDispatchHours"] = "24",
            ["Orders:FarmerDispatchReminderHoursBefore"] = "6",
        }).Build();
        var rules = new FulfillmentRules(f.Clock, config);
        var service = new OrderFulfillmentService(f.Orders, f.Work, rules, f.Clock, f.Files,
            new FakeBooking(AgriSustain.Application.Interfaces.ShipmentBookingResult.Unavailable("unused")),
            refundService: new OrderRefundService(f.Orders, rules, f.Clock));

        Assert.Equal(Outcome.Cancelled, await service.EnforceDispatchDeadlineAsync(501, default));
        Assert.Equal(OrderFulfillmentService.DispatchDeadlineReason(24), f.Seller.OrderStatusHistories.Last().Reason);
    }

    [Fact, Trait("CaseId", "UT-RC-04-CN-101")]
    public void CancelResponseDeadline_Is24HoursAfterRequest()
    {
        var f = CancelRequestedHoursAgo(3);
        var rules = new FulfillmentRules(f.Clock);
        Assert.Equal(f.Clock.Now.UtcDateTime.AddHours(21), rules.CancelResponseDeadline(f.Seller));
    }

    [Fact, Trait("CaseId", "UT-RC-04-CN-102")]
    public async Task CancelRequestNotYetDue_IsLeftPending()
    {
        var f = CancelRequestedHoursAgo(23.9);
        Assert.Equal(Outcome.None, await f.OrderService.EnforceCancelRequestTimeoutAsync(501, default));
        Assert.Equal(SellerOrder.CancelRequested, f.Seller.CancelRequestStatus);
        Assert.Equal("Confirmed", f.Seller.Status);
    }

    [Fact, Trait("CaseId", "UT-RC-04-CN-103")]
    public async Task UnansweredCancelRequest_IsApprovedBySystem_WithFullRefund_Once()
    {
        var f = CancelRequestedHoursAgo(24);

        Assert.Equal(Outcome.Cancelled, await f.OrderService.EnforceCancelRequestTimeoutAsync(501, default));
        Assert.Equal(Outcome.None, await f.OrderService.EnforceCancelRequestTimeoutAsync(501, default));

        Assert.Equal("Cancelled", f.Seller.Status);
        Assert.Equal(SellerOrder.CancelApproved, f.Seller.CancelRequestStatus);
        Assert.Equal(0, f.Batch.ReservedQuantity);
        var refund = Assert.Single(f.Orders.SavedRefunds);
        Assert.Equal(150000, refund.Amount);
        var history = f.Seller.OrderStatusHistories.Last();
        Assert.Null(history.ChangedByUserId);
        Assert.Equal("Cancelled", history.NewStatus);
        Assert.Contains(f.Orders.Audits, a => a.TraceId == "cancel-request-timeout:501" && a.PerformedByUserId == null);
        // MSG232: the customer (102) and the farm (101) each get one in-system notice and one queued e-mail.
        var customer = f.Orders.SavedNotifications.Where(n => n.UserId == 102).ToList();
        Assert.Equal(["InApp", "Email"], customer.Select(n => n.DeliveryChannel));
        Assert.All(customer, n => Assert.EndsWith("Yêu cầu hủy đã được chấp nhận", n.Title));
        Assert.Equal("Pending", customer.Single(n => n.DeliveryChannel == "Email").DeliveryStatus);
        Assert.DoesNotContain(f.Orders.Notifications, n => n.UserId == 102);
        Assert.Equal(2, f.Orders.SavedNotifications.Count(n => n.UserId == 101));
        Assert.Equal(1, f.Work.Commits);
    }

    [Theory, Trait("CaseId", "UT-RC-04-CN-104")]
    [InlineData("declined")]
    [InlineData("shipping")]
    public async Task AnsweredOrShippedRequest_IsNotApproved(string kind)
    {
        var f = CancelRequestedHoursAgo(30);
        if (kind == "declined")
        {
            f.Seller.CancelRequestStatus = SellerOrder.CancelDeclined;
        }
        else
        {
            f.Seller.Status = "Shipping";
        }

        Assert.Equal(Outcome.None, await f.OrderService.EnforceCancelRequestTimeoutAsync(501, default));
        Assert.Empty(f.Orders.SavedRefunds);
        Assert.NotEqual("Cancelled", f.Seller.Status);
    }
}
