using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Xunit;
using Outcome = AgriSustain.Application.Services.OrderFulfillmentService.ConfirmDeadlineOutcome;

namespace AgriSustain.UnitTests.UT1X;

/// <summary>GBR-38: paid retail orders the farm does not confirm in time are reminded, then cancelled.</summary>
[Trait("UseCase", "UC-FAR-06")]
public sealed class FarmerConfirmDeadlineTests
{
    private static CommerceFixture PaidHoursAgo(double hours)
    {
        var f = new CommerceFixture();
        var payment = f.Seller.Order.PaymentTransactions.Single();
        payment.PaymentTransactionId = 1;
        payment.PaidAt = f.Clock.Now.UtcDateTime.AddHours(-hours);
        payment.RequestedAt = payment.PaidAt.Value.AddMinutes(-5);
        return f;
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-001")]
    public void ConfirmDeadline_Is48HoursAfterPayment_ForPaidRetailOrderWaitingForFarm()
    {
        var f = PaidHoursAgo(10);
        var rules = new FulfillmentRules(f.Clock);
        Assert.Equal(f.Clock.Now.UtcDateTime.AddHours(38), rules.ConfirmDeadline(f.Seller));
        Assert.Equal(12, rules.FarmerConfirmReminderHours);
    }

    [Theory, Trait("CaseId", "UT-FAR-06-DL-002")]
    [InlineData("confirmed")]
    [InlineData("preorder")]
    [InlineData("contract")]
    [InlineData("unpaid")]
    [InlineData("wholesale")]
    public async Task OrderWithoutDeadline_IsLeftUnchanged(string kind)
    {
        var f = PaidHoursAgo(60);
        switch (kind)
        {
            case "confirmed": f.Seller.Status = "Confirmed"; break;
            case "preorder": f.Seller.Order.IsPreOrder = true; break;
            case "contract": f.Seller.B2bcontractId = 9; break;
            case "unpaid": f.Seller.Order.PaymentTransactions.Clear(); break;
            case "wholesale": f.Seller.Order.OrderType = "Wholesale"; break;
        }
        string status = f.Seller.Status;

        Assert.Equal(Outcome.None, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));
        Assert.Equal(status, f.Seller.Status);
        Assert.Empty(f.Orders.SavedRefunds);
        Assert.Empty(f.Orders.SavedNotifications);
        Assert.Equal(0, f.Work.Commits);
        Assert.Equal(1, f.Work.Rollbacks);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-003")]
    public async Task BeforeReminderWindow_DoesNothing()
    {
        var f = PaidHoursAgo(35.9);
        Assert.Equal(Outcome.None, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));
        Assert.Empty(f.Orders.SavedNotifications);
        Assert.Equal("Pending", f.Seller.Status);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-004")]
    public async Task InsideReminderWindow_RemindsFarmOnce_ByInAppAndEmail()
    {
        var f = PaidHoursAgo(40);

        Assert.Equal(Outcome.Reminded, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));
        Assert.Equal(Outcome.None, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));

        Assert.Equal("Pending", f.Seller.Status);
        Assert.Equal(2, f.Orders.SavedNotifications.Count);
        Assert.All(f.Orders.SavedNotifications, n => Assert.Equal(101, n.UserId));
        Assert.Single(f.Orders.SavedNotifications, n => n.DeliveryChannel == "InApp" && n.DeliveryStatus == "Sent");
        Assert.Single(f.Orders.SavedNotifications, n => n.DeliveryChannel == "Email" && n.DeliveryStatus == "Pending");
        // Paid 25/10 09:00 UTC, deadline 27/10 09:00 UTC = 16:00 Vietnam time.
        Assert.Contains("16:00 27/10/2026", f.Orders.SavedNotifications[0].Content);
        Assert.Equal(1, f.Work.Commits);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-005")]
    public async Task PastDeadline_CancelsLikeFarmRejection_WithPendingRefund()
    {
        var f = PaidHoursAgo(48);

        Assert.Equal(Outcome.Cancelled, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));

        Assert.Equal("Cancelled", f.Seller.Status);
        Assert.Equal(0, f.Batch.ReservedQuantity);
        Assert.Equal(1, f.Orders.ReleasedHolds);
        var refund = Assert.Single(f.Orders.SavedRefunds);
        Assert.Equal(RefundTransaction.StatusPending, refund.RefundStatus);
        Assert.Equal(150000, refund.Amount);
        Assert.StartsWith("farmer-reject:501:", refund.RequestKey);
        Assert.Equal(OrderFulfillmentService.ConfirmDeadlineReason(48), refund.Reason);
        var history = Assert.Single(f.Seller.OrderStatusHistories);
        Assert.Null(history.ChangedByUserId);
        Assert.Equal("Cancelled", history.NewStatus);
        var audit = Assert.Single(f.Orders.Audits);
        Assert.Equal("confirm-deadline:501", audit.TraceId);
        Assert.Null(audit.PerformedByUserId);
        Assert.Single(f.Orders.Notifications, n => n.UserId == 102);
        Assert.Equal(2, f.Orders.SavedNotifications.Count(n => n.UserId == 101));
        Assert.Equal(1, f.Work.Commits);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-006")]
    public async Task PastDeadline_CheckedAgain_DoesNotCancelOrRefundTwice()
    {
        var f = PaidHoursAgo(50);
        await f.OrderService.EnforceConfirmDeadlineAsync(501, default);
        Assert.Equal(Outcome.None, await f.OrderService.EnforceConfirmDeadlineAsync(501, default));
        Assert.Single(f.Orders.SavedRefunds);
        Assert.Equal(1, f.Work.Commits);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-007")]
    public async Task ConfiguredHours_AreUsed()
    {
        var f = PaidHoursAgo(25);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Orders:FarmerConfirmHours"] = "24",
            ["Orders:FarmerConfirmReminderHoursBefore"] = "6",
        }).Build();
        var rules = new FulfillmentRules(f.Clock, config);
        var service = new OrderFulfillmentService(f.Orders, f.Work, rules, f.Clock, f.Files,
            new FakeBooking(AgriSustain.Application.Interfaces.ShipmentBookingResult.Unavailable("unused")),
            refundService: new OrderRefundService(f.Orders, rules, f.Clock));

        Assert.Equal(Outcome.Cancelled, await service.EnforceConfirmDeadlineAsync(501, default));
        Assert.Equal(OrderFulfillmentService.ConfirmDeadlineReason(24), f.Seller.OrderStatusHistories.Single().Reason);
    }

    [Fact, Trait("CaseId", "UT-FAR-06-DL-008")]
    public async Task FarmRejection_StillUsesSharedCancelSteps()
    {
        var f = PaidHoursAgo(1);
        var result = await f.OrderService.ActAsync(101, 501, "reject", f.Action(explanation: "Hết hàng"), default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("Cancelled", f.Seller.Status);
        Assert.Equal(1, f.Orders.ReleasedHolds);
        Assert.Equal("Hết hàng", Assert.Single(f.Orders.SavedRefunds).Reason);
    }
}
