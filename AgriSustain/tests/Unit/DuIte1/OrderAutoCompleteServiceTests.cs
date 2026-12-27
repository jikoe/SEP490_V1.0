using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Application.Services.Orders;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgriSustain.UnitTests.DuIte1;

/// <summary>GBR-33 / UC-RC-04: the system completes a delivered retail order the RetailCustomer never confirmed.</summary>
public sealed class OrderAutoCompleteServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc);
    private readonly Repository _repository = new();
    private readonly Transactions _transactions = new();

    private OrderAutoCompleteService Service(int? days = null)
    {
        IConfiguration? configuration = days is null ? null : new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Orders:AutoCompleteDaysAfterDelivery"] = days.ToString()
            })
            .Build();
        return new OrderAutoCompleteService(_repository, _transactions,
            new FakeClock(new DateTimeOffset(Now)), configuration);
    }

    private static SellerOrder Farm(long id, string status, DateTime? shippedAt)
    {
        var seller = new SellerOrder { SellerOrderId = id, Status = status };
        if (shippedAt is not null)
        {
            seller.Shipments.Add(new Shipment { ShipmentStatus = "InTransit", ShippedAt = shippedAt });
        }
        return seller;
    }

    private Order Add(long id, params SellerOrder[] farms) => Add(id, "Retail", "Shipping", null, farms);

    private Order Add(long id, string type, string status, DateTime? expected, params SellerOrder[] farms)
    {
        var order = new Order
        {
            OrderId = id, BuyerUserId = 10, OrderCode = $"RC-{id}", OrderType = type, OrderStatus = status,
            ExpectedDeliveryDate = expected
        };
        foreach (var farm in farms)
        {
            order.SellerOrders.Add(farm);
        }
        _repository.Orders.Add(order);
        return order;
    }

    [Fact(DisplayName = "UTC-AC01 Shipped 3 days ago and not confirmed: order and farm part become Completed")]
    public async Task DueOrder_IsCompletedBySystem()
    {
        var order = Add(1, Farm(11, "Shipping", Now.AddDays(-3)));

        int completed = await Service().CompleteDueOrdersAsync(default);

        Assert.Equal(1, completed);
        Assert.Equal("Completed", order.OrderStatus);
        Assert.Equal(Now, order.CompletedAt);
        var farm = order.SellerOrders.Single();
        Assert.Equal("Completed", farm.Status);
        Assert.Equal(Now, farm.ReceivedAt);
        Assert.Equal(Now, farm.DeliveredAt);
        Assert.Equal("Delivered", farm.Shipments.Single().ShipmentStatus);
        var history = farm.OrderStatusHistories.Single();
        Assert.Null(history.ChangedByUserId);
        Assert.Equal(OrderAutoCompleteService.SystemReceiptReason, history.Reason);
        var notice = Assert.Single(_repository.Notifications);
        Assert.Equal(10, notice.UserId);
        Assert.Equal(1, notice.RelatedRecordId);
        Assert.Contains("RC-1", notice.Content);
        Assert.Equal(1, _transactions.Commits);
    }

    [Fact(DisplayName = "UTC-AC02 Waiting period not over yet: order stays Shipping")]
    public async Task NotDueYet_IsUnchanged()
    {
        var order = Add(2, Farm(21, "Shipping", Now.AddDays(-3).AddMinutes(1)));

        Assert.Equal(0, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Shipping", order.OrderStatus);
        Assert.Empty(_repository.Notifications);
    }

    [Fact(DisplayName = "UTC-AC03 Expected delivery date after dispatch: waiting period counts from that date")]
    public async Task ExpectedDeliveryLaterThanDispatch_CountsFromExpectedDate()
    {
        var early = Add(3, "Retail", "Shipping", Now.AddDays(-2), Farm(31, "Shipping", Now.AddDays(-5)));
        var late = Add(4, "Retail", "Shipping", Now.AddDays(-3), Farm(41, "Shipping", Now.AddDays(-6)));

        await Service().CompleteDueOrdersAsync(default);

        Assert.Equal("Shipping", early.OrderStatus);
        Assert.Equal("Completed", late.OrderStatus);
    }

    [Theory(DisplayName = "UTC-AC04 Complaint or refusal awaiting Customer Support blocks auto-complete")]
    [InlineData(DisputeTicket.StatusOpen)]
    [InlineData(DisputeTicket.StatusUnderReview)]
    [InlineData("Reviewing")]
    public async Task OpenComplaint_BlocksCompletion(string ticketStatus)
    {
        var farm = Farm(51, "Shipping", Now.AddDays(-10));
        farm.DisputeTickets.Add(new DisputeTicket { TicketStatus = ticketStatus });
        var order = Add(5, farm);

        Assert.Equal(0, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Shipping", order.OrderStatus);
    }

    [Theory(DisplayName = "UTC-AC05 Another farm has not dispatched yet: the shipped farm part completes, the order stays open")]
    [InlineData("ReadyToShip")]
    [InlineData("Pending")]
    public async Task FarmNotDispatched_OnlyShippedPartCompletes(string otherStatus)
    {
        var order = Add(6, Farm(61, "Shipping", Now.AddDays(-4)), Farm(62, otherStatus, null));

        Assert.Equal(1, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Completed", order.SellerOrders.First().Status);
        Assert.Equal(otherStatus, order.SellerOrders.Last().Status);
        Assert.Equal("Processing", order.OrderStatus);
        Assert.Null(order.CompletedAt);
        Assert.Equal("Một phần đơn hàng đã tự động hoàn tất", Assert.Single(_repository.Notifications).Title);
    }

    [Fact(DisplayName = "UTC-AC06 A refunded farm part is left as it is; the delivered part completes")]
    public async Task RefundedFarm_IsLeftAlone()
    {
        var order = Add(7, "Retail", SellerOrder.StatusRefundPending, null,
            Farm(71, "Shipping", Now.AddDays(-4)), Farm(72, SellerOrder.StatusRefundPending, Now.AddDays(-4)));

        Assert.Equal(1, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Completed", order.SellerOrders.First().Status);
        Assert.Equal(SellerOrder.StatusRefundPending, order.SellerOrders.Last().Status);
    }

    [Fact(DisplayName = "UTC-AC07 Waiting days come from Orders:AutoCompleteDaysAfterDelivery")]
    public async Task ConfiguredWaitingDays_AreUsed()
    {
        var order = Add(8, Farm(81, "Shipping", Now.AddDays(-4)));

        Assert.Equal(0, await Service(days: 5).CompleteDueOrdersAsync(default));
        Assert.Equal("Shipping", order.OrderStatus);
        Assert.Equal(1, await Service(days: 4).CompleteDueOrdersAsync(default));
    }

    [Fact(DisplayName = "UTC-AC08 Wholesale and already completed orders are ignored")]
    public async Task OtherOrders_AreIgnored()
    {
        var wholesale = Add(9, "Wholesale", "Shipping", null, Farm(91, "Shipping", Now.AddDays(-9)));
        var done = Add(10, "Retail", "Completed", null, Farm(101, "Completed", Now.AddDays(-9)));

        Assert.Equal(0, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Shipping", wholesale.OrderStatus);
        Assert.Empty(done.SellerOrders.Single().OrderStatusHistories);
    }

    [Fact(DisplayName = "UTC-AC09 Orders that are not due do not hide due orders on later pages")]
    public async Task BlockedOrders_DoNotStarveLaterOrders()
    {
        for (long id = 1; id <= 60; id++)
        {
            var disputed = Farm(id * 10, "Shipping", Now.AddDays(-4));
            disputed.DisputeTickets.Add(new DisputeTicket { TicketStatus = DisputeTicket.StatusOpen });
            Add(id, disputed, Farm(id * 10 + 1, "Preparing", null));
        }
        var due = Add(61, Farm(611, "Shipping", Now.AddDays(-4)));

        Assert.Equal(1, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal("Completed", due.OrderStatus);
    }

    [Fact(DisplayName = "UTC-AC10 After auto-complete the RetailCustomer can still complain for 48 hours")]
    public async Task AutoCompleted_StartsComplaintWindow()
    {
        var farm = Farm(121, "Shipping", Now.AddDays(-3));
        var item = new OrderItem { OrderItemId = 1, Quantity = 1, ItemStatus = "Active", SellerOrder = farm };
        farm.OrderItems.Add(item);
        var order = Add(12, farm);

        await Service().CompleteDueOrdersAsync(default);

        Assert.True(OrderFeedbackRules.CanComplain(order, item, Now.AddHours(47)));
        Assert.False(OrderFeedbackRules.CanComplain(order, item, Now.AddHours(49)));
    }

    [Fact(DisplayName = "UTC-AC11 A waybill completes only 3 days after the carrier reported its delivery")]
    public async Task Waybill_CountsFromCarrierDelivery()
    {
        var undelivered = Add(13, Farm(131, "Shipping", Now.AddDays(-30)));
        var recent = Add(14, Farm(141, "Shipping", Now.AddDays(-30)));
        // Delivered before the expected date: the carrier's time counts.
        var due = Add(15, "Retail", "Shipping", Now.AddDays(2), Farm(151, "Shipping", Now.AddDays(-30)));
        foreach (var order in new[] { undelivered, recent, due })
        {
            order.SellerOrders.Single().Shipments.Single().TrackingNumber = $"GS{order.OrderId}";
        }
        recent.SellerOrders.Single().Shipments.Single().DeliveredAt = Now.AddDays(-2);
        due.SellerOrders.Single().Shipments.Single().DeliveredAt = Now.AddDays(-3);

        Assert.Equal(1, await Service().CompleteDueOrdersAsync(default));
        Assert.Equal(("Shipping", "Shipping", "Completed"),
            (undelivered.OrderStatus, recent.OrderStatus, due.OrderStatus));
    }

    private sealed class Repository : IOrderAutoCompleteRepository
    {
        public List<Order> Orders { get; } = [];
        public List<Notification> Notifications { get; } = [];

        public Task<IReadOnlyList<Order>> ShippedRetailOrdersAsync(DateTime shippedBefore, long afterOrderId,
            int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Order>>(Orders.Where(o => o.OrderId > afterOrderId)
                .OrderBy(o => o.OrderId).Take(limit).ToList());

        public void AddNotification(Notification notification) => Notifications.Add(notification);
    }

    private sealed class Transactions : IUseCaseUnitOfWork
    {
        public int Commits { get; private set; }

        public Task<ITransaction> BeginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ITransaction>(new Transaction(this));

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class Transaction(Transactions owner) : ITransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                owner.Commits++;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
