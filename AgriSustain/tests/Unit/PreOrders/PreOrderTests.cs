using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.PreOrders;

/// <summary>BR-PRE-01..06 rules (PreOrderRules) without persistence.</summary>
public sealed class PreOrderRulesTests
{
    private static PreOrderCampaign Campaign(string status = PreOrderRules.Active) => new()
    {
        Status = status, StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
        TargetYield = 100m, CommittedYield = 20m, DeliveryFrom = new DateOnly(2027, 1, 25),
        DeliveryTo = new DateOnly(2027, 1, 27)
    };

    [Theory(DisplayName = "[BR-PRE-01] Campaign status follows the start and cut-off days (JOB-14)")]
    [InlineData(PreOrderRules.Upcoming, "2026-11-30", PreOrderRules.Upcoming)]
    [InlineData(PreOrderRules.Upcoming, "2026-12-01", PreOrderRules.Active)]
    [InlineData(PreOrderRules.Active, "2026-12-31", PreOrderRules.Active)]
    [InlineData(PreOrderRules.Active, "2027-01-01", PreOrderRules.Closed)]
    [InlineData(PreOrderRules.Draft, "2026-12-15", PreOrderRules.Draft)]
    public void EffectiveStatus_FollowsDates(string stored, string today, string expected)
    {
        Assert.Equal(expected, PreOrderRules.EffectiveStatus(Campaign(stored), DateOnly.Parse(today)));
    }

    [Fact(DisplayName = "[BR-PRE-02] A campaign whose target is committed closes")]
    public void EffectiveStatus_TargetReached_Closed()
    {
        var campaign = Campaign();
        campaign.CommittedYield = 100m;

        Assert.Equal(PreOrderRules.Closed, PreOrderRules.EffectiveStatus(campaign, new DateOnly(2026, 12, 10)));
    }

    [Fact(DisplayName = "[BR-PRE-02] Remaining = target − committed − unexpired holds")]
    public void Remaining_IgnoresExpiredHolds()
    {
        var now = new DateTime(2026, 12, 4, 3, 0, 0);
        var campaign = Campaign();
        campaign.PreOrderReservations.Add(new PreOrderReservation
        {
            Quantity = 5m, ReservationStatus = PreOrderRules.Reserved, ExpiresAt = now.AddMinutes(5)
        });
        campaign.PreOrderReservations.Add(new PreOrderReservation
        {
            Quantity = 7m, ReservationStatus = PreOrderRules.Reserved, ExpiresAt = now.AddMinutes(-1)
        });

        Assert.Equal(75m, PreOrderRules.Remaining(campaign, now));
    }

    [Theory(DisplayName = "[BR-PRE-05] Refund percent when the customer cancels")]
    [InlineData("2026-12-31", false, 100)]   // up to the cut-off day
    [InlineData("2027-01-01", false, 90)]    // after the cut-off day
    [InlineData("2027-01-01", true, 100)]    // delivery rescheduled after the pre-order
    [InlineData("2027-01-27", false, 90)]    // last day of the delivery window is still 90%
    [InlineData("2027-01-28", false, 100)]   // late (after delivery-to): 100%
    public void RefundPercent_ByRule(string today, bool rescheduled, int expected)
    {
        var campaign = Campaign();
        var orderDate = new DateTime(2026, 12, 5);
        if (rescheduled)
        {
            campaign.RescheduledAt = new DateTime(2026, 12, 20);
        }

        Assert.Equal(expected, PreOrderRules.RefundPercent(campaign, orderDate, DateOnly.Parse(today)));
    }

    [Fact(DisplayName = "[BR-PRE-05] A cancelled campaign refunds 100%")]
    public void RefundPercent_CampaignCancelled_Full()
    {
        Assert.Equal(100, PreOrderRules.RefundPercent(Campaign(PreOrderRules.Cancelled), new DateTime(2026, 12, 5),
            new DateOnly(2027, 1, 10)));
    }

    [Fact(DisplayName = "[BR-PRE-05] 90% of the goods plus the whole delivery fee; 10% is compensation")]
    public void RefundAmounts_NinetyPercent()
    {
        var order = new Order { TotalAmount = 200_000m, DeliveryFee = 30_000m, FinalAmount = 230_000m };

        var (refund, compensation) = PreOrderRules.RefundAmounts(order, 90);

        Assert.Equal((210_000m, 20_000m), (refund, compensation));
    }

    [Fact(DisplayName = "[BR-PRE-01] Dates must follow start ≤ cut-off ≤ harvest ≤ delivery from ≤ delivery to")]
    public void ValidateTerms_InvalidDates()
    {
        var today = new DateOnly(2026, 12, 4);
        var errors = PreOrderRules.ValidateTerms("Xoài Tết", 50_000m, 100m, 10m, today, today.AddDays(60),
            today.AddDays(40), today.AddDays(30), today.AddDays(20), today, false);

        Assert.Contains("cutOffDate", errors.Keys);
        Assert.Contains("deliveryFrom", errors.Keys);
        Assert.Contains("deliveryTo", errors.Keys);
    }

    [Theory(DisplayName = "[BR-PRE-01] Price rules against the retail price")]
    [InlineData(60_000, 60_000, false, false)]
    [InlineData(60_001, 60_000, true, false)]
    [InlineData(29_999, 60_000, false, true)]
    [InlineData(30_000, 60_000, false, false)]
    public void PriceRules(int price, int retail, bool above, bool low)
    {
        Assert.Equal((above, low), (PreOrderRules.PriceAboveRetail(price, retail), PreOrderRules.PriceUnusuallyLow(price, retail)));
    }

    [Theory(DisplayName = "[UC-FAR-05] Status filter groups")]
    [InlineData("", "")]
    [InlineData("Draft", "Draft")]
    [InlineData("Running", "Upcoming,Active")]
    [InlineData("Delivering", "Closed,Fulfilling")]
    [InlineData("Ended", "Completed,Cancelled")]
    [InlineData("Active", "Active")]
    public void FilterStatuses_Groups(string filter, string expected)
    {
        Assert.Equal(expected, string.Join(",", PreOrderRules.FilterStatuses(filter)!));
    }

    [Fact(DisplayName = "[UC-FAR-05] Unknown status filter is refused")]
    public void FilterStatuses_Unknown_Null()
    {
        Assert.Null(PreOrderRules.FilterStatuses("Whatever"));
    }

    [Fact(DisplayName = "[BR-PRE-01] Per-customer maximum cannot exceed the target")]
    public void ValidateTerms_MaxAboveTarget()
    {
        var today = new DateOnly(2026, 12, 4);
        var errors = PreOrderRules.ValidateTerms("Xoài Tết", 50_000m, 10m, 20m, today, today.AddDays(10),
            today.AddDays(20), today.AddDays(25), today.AddDays(27), today, false);

        Assert.Equal("maxPerCustomer", Assert.Single(errors.Keys));
    }
}

/// <summary>UC-RC-09 Place and Manage Pre-Order with in-memory doubles.</summary>
public sealed class RetailPreOrderServiceTests
{
    private readonly PreOrderWorld _world = new();

    [Fact(DisplayName = "[UC-FAR-05] Farmer pre-order list shows every pre-order with its group and counts")]
    public async Task FarmerPreOrderList_GroupsAndFilters()
    {
        await _world.PaidPreOrderAsync(4m);
        var unpaid = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(2m), default);
        await _world.Customer().PlaceAsync(new PlaceOrderRequest(unpaid.Value!.Id, Guid.NewGuid().ToString("D"), true), default);

        var all = (await _world.Farmer().ListPreOrdersAsync(new FarmerPreOrderQuery(null, null, null), default)).Value!;
        var harvest = (await _world.Farmer().ListPreOrdersAsync(
            new FarmerPreOrderQuery(null, "AwaitingHarvest", null), default)).Value!;
        var bad = await _world.Farmer().ListPreOrdersAsync(new FarmerPreOrderQuery(null, "Whatever", null), default);

        Assert.Equal(2, all.Total);
        Assert.Equal((1, 1), (all.Counts["AwaitingHarvest"], all.Counts["AwaitingPayment"]));
        Assert.Equal(4m, Assert.Single(harvest.Items).Quantity);
        Assert.False(bad.IsSuccess);
    }

    [Theory(DisplayName = "[UC-RC-09] Quantity must be a whole number of at least 1")]
    [InlineData(0.996)]
    [InlineData(2.5)]
    [InlineData(0)]
    public async Task Quote_NonWholeQuantity_Refused(double quantity)
    {
        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest((decimal)quantity), default);

        Assert.False(result.IsSuccess);
        Assert.Contains("Quantity", result.Error!.Fields!.Keys);
    }

    [Fact(DisplayName = "[UC-RC-09] Quote prices the goods, adds the Goship fee and stores the summary")]
    public async Task Quote_Valid_Stored()
    {
        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(4m), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var quote = result.Value!;
        Assert.Equal((200_000m, 30_000m, 230_000m), (quote.Subtotal, quote.DeliveryFee, quote.Total));
        Assert.Equal(RetailPreOrderService.QuoteKind, quote.Kind);
        Assert.Single(_world.Store.Quotes);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG206] Quantity above the per-customer maximum")]
    public async Task Quote_AboveMaximum_Msg206()
    {
        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(11m), default);

        Assert.Equal("MSG206", result.Error?.Code);
        Assert.Contains("10", result.Error!.Message);
        Assert.Empty(_world.Store.Quotes);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG206] Pending pre-orders of the customer count toward the maximum")]
    public async Task Quote_ExistingPreOrderCounts_Msg206()
    {
        await _world.PaidPreOrderAsync(8m);

        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(3m), default);

        Assert.Equal("MSG206", result.Error?.Code);
        Assert.Contains("2", result.Error!.Message);
    }

    [Fact(DisplayName = "[UC-RC-09 BR-PRE-02] The season capacity left after offtake limits the quantity")]
    public async Task Quote_SeasonCapacity_Limits()
    {
        _world.Campaign.MaxPerCustomer = null;
        _world.Store.Offtake[0].CommittedQuantity = 997m;

        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(4m), default);

        Assert.Equal("MSG206", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG207] A campaign past its cut-off day accepts no pre-order")]
    public async Task Quote_AfterCutOff_Msg207()
    {
        _world.Clock.Now = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);

        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default);

        Assert.Equal("MSG207", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09] A product with stock is bought from the cart, not pre-ordered")]
    public async Task Quote_InStock_Refused()
    {
        _world.Store.Stock = 5m;

        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default);

        Assert.Equal("PRODUCT_IN_STOCK", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG117] Address without delivery service")]
    public async Task Quote_NoDeliveryService_Msg117()
    {
        _world.Shipping.Unsupported = true;

        var result = await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default);

        Assert.Equal("MSG117", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09] A Farmer cannot pre-order")]
    public async Task Quote_Farmer_Forbidden()
    {
        var result = await _world.Customer(PreOrderWorld.FarmerUserId).QuoteAsync(PreOrderWorld.QuoteRequest(), default);

        Assert.Equal("FORBIDDEN", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09 Step 9] Place creates a separate PreOrder order held until the payment deadline")]
    public async Task Place_CreatesPreOrder()
    {
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(4m), default)).Value!;
        var key = Guid.NewGuid().ToString("D");

        var result = await _world.Customer().PlaceAsync(new PlaceOrderRequest(quote.Id, key, true), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var order = Assert.Single(_world.Store.Orders);
        Assert.Equal((PreOrderRules.OrderType, true, "PendingPayment", 230_000m),
            (order.OrderType, order.IsPreOrder, order.OrderStatus, order.FinalAmount));
        Assert.StartsWith("RC-", order.OrderCode);
        var item = order.SellerOrders.Single().OrderItems.Single();
        Assert.Equal((100L, 4m, PreOrderRules.ItemPreOrdered), (item.PreOrderCampaignId!.Value, item.Quantity, item.ItemStatus));
        var reservation = item.PreOrderReservation!;
        Assert.Equal((PreOrderRules.Reserved, 100m, order.ReservationExpiresAt!.Value),
            (reservation.ReservationStatus, reservation.DepositPercentageSnapshot, reservation.ExpiresAt));
        Assert.Equal(PreOrderWorld.T0.UtcDateTime.AddMinutes(15), order.ReservationExpiresAt);
        var payment = Assert.Single(order.PaymentTransactions);
        Assert.Equal(("SePay", 230_000m), (payment.GatewayProvider, payment.Amount));
        Assert.Equal(496m, PreOrderRules.Remaining(_world.Campaign, PreOrderWorld.T0.UtcDateTime));
    }

    [Fact(DisplayName = "[UC-RC-09 MSG119] The same request returns the existing pre-order")]
    public async Task Place_Repeated_Msg119()
    {
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default)).Value!;
        var request = new PlaceOrderRequest(quote.Id, Guid.NewGuid().ToString("D"), true);
        await _world.Customer().PlaceAsync(request, default);

        var again = await _world.Customer().PlaceAsync(request, default);

        Assert.True(again.Value!.IsDuplicate);
        Assert.Single(_world.Store.Orders);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG-CO-04] An expired summary is not placed")]
    public async Task Place_ExpiredQuote_Refused()
    {
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default)).Value!;
        _world.Clock.Now = PreOrderWorld.T0.AddMinutes(6);

        var result = await _world.Customer().PlaceAsync(
            new PlaceOrderRequest(quote.Id, Guid.NewGuid().ToString("D"), true), default);

        Assert.Equal("QUOTE_EXPIRED", result.Error?.Code);
        Assert.Empty(_world.Store.Orders);
    }

    [Fact(DisplayName = "[UC-RC-09 MSG118] A changed delivery fee is confirmed again")]
    public async Task Place_FeeChanged_Msg118()
    {
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default)).Value!;
        _world.Shipping.Fee = 35_000m;

        var result = await _world.Customer().PlaceAsync(
            new PlaceOrderRequest(quote.Id, Guid.NewGuid().ToString("D"), true), default);

        Assert.Equal("MSG118", result.Error?.Code);
        Assert.Empty(_world.Store.Orders);
    }

    [Fact(DisplayName = "[UC-RC-09 BR-PRE-05] Cancel before the cut-off refunds 100% and frees the quantity")]
    public async Task Cancel_BeforeCutOff_Full()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        _world.Store.Account = new UserBankAccount { BankCode = "VCB", AccountNumber = "0011", AccountHolder = "KHACH A" };

        var result = await _world.Customer().CancelAsync(order.OrderId, new CancelPreOrderRequest(true, 230_000m), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((100, 230_000m, 0m), (result.Value!.RefundPercent, result.Value.RefundAmount, result.Value.Compensation));
        Assert.Equal("Cancelled", order.OrderStatus);
        Assert.Equal(0m, _world.Campaign.CommittedYield);
        var refund = Assert.Single(order.PaymentTransactions.Single().RefundTransactions);
        Assert.Equal((230_000m, "Pending", "VCB"), (refund.Amount, refund.RefundStatus, refund.ReceiverBankCode));
        Assert.StartsWith("preorder-cancel:", refund.RequestKey);
        Assert.Equal(PreOrderRules.ReservationCancelled,
            order.SellerOrders.Single().OrderItems.Single().PreOrderReservation!.ReservationStatus);
    }

    [Fact(DisplayName = "[UC-RC-09 BR-PRE-05] Cancel after the cut-off refunds 90% of the goods and the whole fee")]
    public async Task Cancel_AfterCutOff_NinetyPercent()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        _world.Clock.Now = new DateTimeOffset(2027, 1, 2, 3, 0, 0, TimeSpan.Zero);

        var result = await _world.Customer().CancelAsync(order.OrderId, new CancelPreOrderRequest(true, null), default);

        Assert.Equal((90, 210_000m, 20_000m), (result.Value!.RefundPercent, result.Value.RefundAmount, result.Value.Compensation));
        Assert.Contains(_world.Store.Audits, x => x.Action == "PreOrderCancel" && x.NewValue!.Contains("20000"));
    }

    [Fact(DisplayName = "[UC-RC-09 MSG209] A refund that changed since it was shown is confirmed again")]
    public async Task Cancel_RefundChanged_Conflict()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        _world.Clock.Now = new DateTimeOffset(2027, 1, 2, 3, 0, 0, TimeSpan.Zero);

        var result = await _world.Customer().CancelAsync(order.OrderId, new CancelPreOrderRequest(true, 230_000m), default);

        Assert.Equal("REFUND_CHANGED", result.Error?.Code);
        Assert.Equal(PreOrderRules.AwaitingHarvest, order.OrderStatus);
    }

    [Fact(DisplayName = "[UC-RC-09] An unpaid pre-order cannot be cancelled with a refund")]
    public async Task Cancel_Unpaid_NotAllowed()
    {
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(), default)).Value!;
        var placed = await _world.Customer().PlaceAsync(
            new PlaceOrderRequest(quote.Id, Guid.NewGuid().ToString("D"), true), default);

        var result = await _world.Customer().CancelAsync(placed.Value!.Id, new CancelPreOrderRequest(true, null), default);

        Assert.Equal("CANCEL_NOT_ALLOWED", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09] My pre-orders show the refund the Cancel action gives now")]
    public async Task Mine_ShowsRefund()
    {
        await _world.PaidPreOrderAsync(4m);

        var mine = Assert.Single((await _world.Customer().MineAsync(default)).Value!);

        Assert.Equal((true, 100, 230_000m), (mine.CanCancel, mine.RefundPercent, mine.RefundAmount));
    }

    [Fact(DisplayName = "[UC-MKT-02 MSG205] The product page shows an Active campaign when out of stock")]
    public async Task ForProduct_OutOfStock_CanPreOrder()
    {
        var view = (await _world.Customer().ForProductAsync(20, default)).Value!;

        Assert.True(view.CanPreOrder);
        Assert.StartsWith("MSG205", view.Badge);
    }
}

/// <summary>UC-FAR-05 Manage Pre-Order Campaign with in-memory doubles.</summary>
public sealed class FarmerPreOrderCampaignServiceTests
{
    private readonly PreOrderWorld _world = new();

    public FarmerPreOrderCampaignServiceTests()
    {
        // The sample Active campaign is a different product's history for most tests.
        _world.Campaign.Status = PreOrderRules.Cancelled;
    }

    private static PreOrderCampaignSaveRequest Request(decimal target = 400m, bool open = true,
        DateOnly? start = null, decimal price = 50_000m) =>
        new("Xoài Tết 2027", 20, 40, price, target, 10m, start ?? PreOrderWorld.Today, new DateOnly(2026, 12, 31),
            new DateOnly(2027, 1, 25), new DateOnly(2027, 1, 27), open, null);

    [Fact(DisplayName = "[UC-FAR-05 MSG197] Opening a campaign that starts today makes it Active")]
    public async Task Save_OpenToday_Active()
    {
        var result = await _world.Farmer().SaveAsync(null, Request(), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.StartsWith("MSG197", result.Value!.Message);
        var campaign = _world.Store.Campaigns.Last();
        Assert.Equal((PreOrderRules.Active, 400m, 100m), (campaign.Status, campaign.TargetYield, campaign.DepositPercentage));
        Assert.Contains(_world.Store.Audits, x => x.Action == "PreOrderCampaignCreate");
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG196] Save Draft keeps the campaign out of sale")]
    public async Task Save_Draft()
    {
        var result = await _world.Farmer().SaveAsync(null, Request(open: false), default);

        Assert.StartsWith("MSG196", result.Value!.Message);
        Assert.Equal(PreOrderRules.Draft, _world.Store.Campaigns.Last().Status);
    }

    [Fact(DisplayName = "[UC-FAR-05] A future start date makes the campaign Upcoming")]
    public async Task Save_FutureStart_Upcoming()
    {
        await _world.Farmer().SaveAsync(null, Request(start: new DateOnly(2026, 12, 10)), default);

        Assert.Equal(PreOrderRules.Upcoming, _world.Store.Campaigns.Last().Status);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG198] Target above yield − offtake − other campaigns")]
    public async Task Save_TargetOverCapacity_Msg198()
    {
        var result = await _world.Farmer().SaveAsync(null, Request(target: 701m), default);

        Assert.Equal("MSG198", result.Error?.Code);
        Assert.Contains("700", result.Error!.Message);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG212] The pre-order price cannot be above the retail price")]
    public async Task Save_PriceAboveRetail_Msg212()
    {
        var result = await _world.Farmer().SaveAsync(null, Request(price: 60_001m), default);

        Assert.Equal("MSG212", result.Error?.Code);
        Assert.Contains("preOrderPrice", result.Error!.Fields!.Keys);
    }

    [Fact(DisplayName = "[UC-FAR-05 BR-PRE-01] A pre-order price equal to the retail price is accepted")]
    public async Task Save_PriceEqualRetail_Accepted()
    {
        var result = await _world.Farmer().SaveAsync(null, Request(price: 60_000m), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG199] Inconsistent dates")]
    public async Task Save_InvalidDates_Msg199()
    {
        var request = Request() with { DeliveryFrom = new DateOnly(2027, 1, 10) };   // before the expected harvest

        var result = await _world.Farmer().SaveAsync(null, request, default);

        Assert.Contains("deliveryFrom", result.Error!.Fields!.Keys);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG200] A product with an open campaign cannot open another")]
    public async Task Save_SecondOpenCampaign_Msg200()
    {
        _world.Campaign.Status = PreOrderRules.Active;
        _world.Campaign.TargetYield = 100m;

        var result = await _world.Farmer().SaveAsync(null, Request(target: 100m), default);

        Assert.Equal("MSG200", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG200] A harvested crop season cannot be sold in advance")]
    public async Task Save_SeasonHarvesting_Msg200()
    {
        _world.Season.Status = "Harvesting";

        var result = await _world.Farmer().SaveAsync(null, Request(), default);

        Assert.Equal("MSG200", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05 BR-PRE-03] An Active campaign keeps its price")]
    public async Task Save_ActivePriceChange_Locked()
    {
        _world.Campaign.Status = PreOrderRules.Active;

        var result = await _world.Farmer().SaveAsync(100, Request(price: 55_000m) with
        {
            StartDate = new DateOnly(2026, 12, 1), TargetQuantity = 500m
        }, default);

        Assert.Equal("CAMPAIGN_TERMS_LOCKED", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05 BR-PRE-03] An Active campaign can raise its target within capacity")]
    public async Task Save_ActiveRaiseTarget()
    {
        _world.Campaign.Status = PreOrderRules.Active;

        var result = await _world.Farmer().SaveAsync(100, Request(target: 600m) with
        {
            StartDate = new DateOnly(2026, 12, 1)
        }, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(600m, _world.Campaign.TargetYield);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG207] Close early stops new pre-orders")]
    public async Task Close_Active_Closed()
    {
        _world.Campaign.Status = PreOrderRules.Active;

        var result = await _world.Farmer().CloseAsync(100, new PreOrderCampaignCloseRequest(null), default);

        Assert.StartsWith("MSG207", result.Value!.Message);
        Assert.Equal(PreOrderRules.Closed, _world.Campaign.Status);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG201 / MSG202] Delivery can be rescheduled only once and customers are told")]
    public async Task Reschedule_Once()
    {
        _world.Campaign.Status = PreOrderRules.Active;
        await _world.PaidPreOrderAsync(4m);
        var request = new PreOrderRescheduleRequest(new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 3),
            "Mưa lớn kéo dài làm xoài chín muộn hơn dự kiến.", null);

        var first = await _world.Farmer().RescheduleAsync(100, request, default);
        var second = await _world.Farmer().RescheduleAsync(100, request with { DeliveryTo = new DateOnly(2027, 2, 4) },
            default);

        Assert.StartsWith("MSG201", first.Value!.Message);
        Assert.Equal(1, first.Value.AffectedOrders);
        Assert.Equal(new DateOnly(2027, 2, 3), _world.Campaign.DeliveryTo);
        Assert.Contains(_world.Store.Notifications, x => x.UserId == PreOrderWorld.BuyerId && x.DeliveryChannel == "Email");
        Assert.Equal("MSG202", second.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG204] Cancelling the campaign refunds every paid pre-order in full")]
    public async Task Cancel_RefundsPaidPreOrders()
    {
        _world.Campaign.Status = PreOrderRules.Active;
        var paid = await _world.PaidPreOrderAsync(4m);
        var quote = (await _world.Customer().QuoteAsync(PreOrderWorld.QuoteRequest(2m), default)).Value!;
        var unpaid = (await _world.Customer().PlaceAsync(
            new PlaceOrderRequest(quote.Id, Guid.NewGuid().ToString("D"), true), default)).Value!;

        var result = await _world.Farmer().CancelAsync(100,
            new PreOrderCampaignCancelRequest("Sâu bệnh làm mất trắng vườn xoài năm nay.", null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.StartsWith("MSG204", result.Value!.Message);
        Assert.Equal(1, result.Value.AffectedOrders);
        Assert.Equal(PreOrderRules.Cancelled, _world.Campaign.Status);
        Assert.Equal("Cancelled", paid.OrderStatus);
        Assert.Equal(230_000m, paid.PaymentTransactions.Single().RefundTransactions.Single().Amount);
        var unpaidOrder = _world.Store.Orders.Single(x => x.OrderId == unpaid.Id);
        Assert.Equal("Cancelled", unpaidOrder.OrderStatus);
        Assert.Empty(unpaidOrder.PaymentTransactions.Single().RefundTransactions);
        Assert.Equal(PreOrderRules.Released,
            unpaidOrder.SellerOrders.Single().OrderItems.Single().PreOrderReservation!.ReservationStatus);
        Assert.Equal(0m, _world.Campaign.CommittedYield);
    }

    [Fact(DisplayName = "[UC-FAR-05] Cancellation needs a reason of at least 20 characters")]
    public async Task Cancel_ShortReason_Validation()
    {
        _world.Campaign.Status = PreOrderRules.Active;

        var result = await _world.Farmer().CancelAsync(100, new PreOrderCampaignCancelRequest("ngắn", null), default);

        Assert.Contains("reason", result.Error!.Fields!.Keys);
        Assert.Equal(PreOrderRules.Active, _world.Campaign.Status);
    }

    [Fact(DisplayName = "[UC-FAR-05 MSG122] A stale version is refused")]
    public async Task Close_StaleVersion_Msg122()
    {
        _world.Campaign.Status = PreOrderRules.Active;

        var result = await _world.Farmer().CloseAsync(100, new PreOrderCampaignCloseRequest("123"), default);

        Assert.Equal("MSG122", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] Only an approved Farmer manages campaigns")]
    public async Task Options_Customer_Forbidden()
    {
        var result = await _world.Farmer(PreOrderWorld.BuyerId).OptionsAsync(default);

        Assert.Equal("MSG121", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05 BR-PRE-02] Options show the target the season still accepts")]
    public async Task Options_SeasonCapacity()
    {
        var options = (await _world.Farmer().OptionsAsync(default)).Value!;

        var season = Assert.Single(options.Seasons);
        Assert.Equal((300m, 0m, 700m), (season.OfftakeCommitted, season.OtherCampaigns, season.MaxTarget));
    }
}

/// <summary>JOB-14 Pre-Order Campaign Lifecycle.</summary>
public sealed class PreOrderLifecycleServiceTests
{
    [Fact(DisplayName = "[JOB-14] Upcoming opens on its start day; Active closes after its cut-off day")]
    public async Task Run_ChangesStatuses()
    {
        var world = new PreOrderWorld();
        world.Campaign.Status = PreOrderRules.Upcoming;
        var service = new PreOrderLifecycleService(world.Store, world.UnitOfWork, world.Clock);

        Assert.Equal(1, await service.RunAsync(default));
        Assert.Equal(PreOrderRules.Active, world.Campaign.Status);
        Assert.Equal(0, await service.RunAsync(default));

        world.Clock.Now = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, await service.RunAsync(default));
        Assert.Equal(PreOrderRules.Closed, world.Campaign.Status);
        Assert.Contains(world.Store.Notifications, x => x.UserId == PreOrderWorld.FarmerUserId);
    }
}

/// <summary>BR-PRE-04 Allocate Harvest (UC-FAR-05) and JOB-15.</summary>
public sealed class PreOrderAllocationTests
{
    private readonly PreOrderWorld _world = new();

    private HarvestBatch Batch(decimal quantity, long id = 900)
    {
        var batch = new HarvestBatch
        {
            HarvestBatchId = id, ProductId = 20, CropSeasonId = 40, BatchCode = $"B{id}", Status = "Available",
            ActualHarvestDate = new DateOnly(2026, 12, 1), StockEnteredAt = PreOrderWorld.T0.UtcDateTime.AddDays(-1),
            HarvestYield = quantity, AvailableQuantity = quantity
        };
        _world.Store.Batches.Add(batch);
        return batch;
    }

    private async Task<(Order First, Order Second)> TwoPaidAsync()
    {
        var first = await _world.PaidPreOrderAsync(4m);
        var second = await _world.PaidPreOrderAsync(3m);
        _world.Campaign.Status = PreOrderRules.Closed;
        return (first, second);
    }

    [Fact(DisplayName = "[BR-PRE-04] An Active campaign cannot allocate yet")]
    public async Task Allocate_Active_Refused()
    {
        await _world.PaidPreOrderAsync(4m);
        Batch(10m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        Assert.Equal("CAMPAIGN_NOT_CLOSED", result.Error?.Code);
    }

    [Fact(DisplayName = "[BR-PRE-04] Enough harvest serves every pre-order and the rest stays stock")]
    public async Task Allocate_Enough_AllServed()
    {
        var (first, second) = await TwoPaidAsync();
        var batch = Batch(10m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(("Processing", "Processing"), (first.OrderStatus, second.OrderStatus));
        Assert.Equal(PreOrderAllocation.ReadyToShip, first.SellerOrders.Single().Status);
        var item = first.SellerOrders.Single().OrderItems.Single();
        Assert.Equal((4m, 900L, PreOrderAllocation.ItemAllocated), (item.OrderItemBatchAllocations.Sum(x => x.AllocatedQuantity), item.HarvestBatchId!.Value, item.ItemStatus));
        Assert.Equal((3m, 7m), (batch.AvailableQuantity, batch.ReservedQuantity));
        Assert.Equal(2, _world.Store.Movements.Count);
        Assert.Equal(PreOrderRules.Fulfilling, _world.Campaign.Status);
    }

    [Fact(DisplayName = "[BR-PRE-04] Before the last harvest the queue stops at the first pre-order that does not fit")]
    public async Task Allocate_NotLast_StopsInOrder()
    {
        var (first, second) = await TwoPaidAsync();
        Batch(5m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(("Processing", PreOrderRules.AwaitingHarvest), (first.OrderStatus, second.OrderStatus));
    }

    [Fact(DisplayName = "[BR-PRE-04] Not enough for the next pre-order before the last harvest")]
    public async Task Allocate_NotLast_NothingFits()
    {
        await TwoPaidAsync();
        Batch(2m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        Assert.Equal("NOT_ENOUGH_HARVEST", result.Error?.Code);
    }

    [Fact(DisplayName = "[BR-PRE-04] At the last harvest the next pre-order is served in part and the shortfall refunded")]
    public async Task Allocate_Last_PartialRefund()
    {
        var (first, second) = await TwoPaidAsync();
        Batch(5m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(true, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var item = second.SellerOrders.Single().OrderItems.Single();
        Assert.Equal((1m, 50_000m, 80_000m), (item.Quantity, item.SubTotal, second.FinalAmount));
        var refund = Assert.Single(second.PaymentTransactions.Single().RefundTransactions);
        Assert.Equal(100_000m, refund.Amount);
        Assert.StartsWith("preorder-shortfall:", refund.RequestKey);
        Assert.Equal("Processing", second.OrderStatus);
        Assert.Equal(5m, _world.Campaign.CommittedYield);
    }

    [Fact(DisplayName = "[BR-PRE-04] At the last harvest a pre-order with nothing left is cancelled and refunded in full")]
    public async Task Allocate_Last_NothingLeft_Cancelled()
    {
        var (first, second) = await TwoPaidAsync();
        Batch(4m);

        await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(true, null), default);

        Assert.Equal(("Processing", "Cancelled"), (first.OrderStatus, second.OrderStatus));
        Assert.Equal(180_000m, second.PaymentTransactions.Single().RefundTransactions.Single().Amount);
    }

    [Fact(DisplayName = "[BR-PRE-04] Preview shows stock and what would be served now")]
    public async Task Preview_ShowsQueue()
    {
        await TwoPaidAsync();
        Batch(5m);

        var preview = (await _world.Farmer().AllocationPreviewAsync(100, default)).Value!;

        Assert.Equal((5m, 7m, 2, 4m, 1), (preview.AvailableQuantity, preview.WaitingQuantity, preview.WaitingOrders,
            preview.ServedNow, preview.ServedOrdersNow));
    }

    [Fact(DisplayName = "[JOB-15] A pre-order late after the delivery-to day is notified once")]
    public async Task Lifecycle_Late_NotifiedOnce()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        _world.Clock.Now = new DateTimeOffset(2027, 1, 28, 3, 0, 0, TimeSpan.Zero);
        var service = new PreOrderLifecycleService(_world.Store, _world.UnitOfWork, _world.Clock);

        await service.RunAsync(default);
        await service.RunAsync(default);

        Assert.Equal(2, _world.Store.Notifications.Count(x => x.PayloadJson!.StartsWith($"preorder-late:{order.OrderId}:")));
        Assert.Single(_world.Store.Notifications, x => x.PayloadJson == $"preorder-late-farmer:{order.OrderId}");
    }

    [Fact(DisplayName = "[JOB-14] A Fulfilling campaign whose pre-orders are finished is Completed")]
    public async Task Lifecycle_Fulfilled_Completed()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        _world.Campaign.Status = PreOrderRules.Fulfilling;
        order.SellerOrders.Single().Status = "Completed";
        var service = new PreOrderLifecycleService(_world.Store, _world.UnitOfWork, _world.Clock);

        await service.RunAsync(default);

        Assert.Equal(PreOrderRules.Completed, _world.Campaign.Status);
    }
}

/// <summary>UC-FAR-05 stock hold: the harvest of a pre-order season stays off sale until the Farmer opens it.</summary>
public sealed class PreOrderStockHoldTests
{
    private readonly PreOrderWorld _world = new();

    private HarvestBatch HeldBatch(decimal quantity, long id = 900)
    {
        var batch = new HarvestBatch
        {
            HarvestBatchId = id, ProductId = 20, CropSeasonId = 40, BatchCode = $"B{id}", Status = "Available",
            ActualHarvestDate = new DateOnly(2026, 12, 1), StockEnteredAt = PreOrderWorld.T0.UtcDateTime.AddDays(-1),
            HarvestYield = quantity, AvailableQuantity = quantity
        };
        _world.Store.Batches.Add(batch);
        new PreOrderStockHold(_world.Store).HoldAsync(batch, default).GetAwaiter().GetResult();
        return batch;
    }

    private async Task<(Order First, Order Second)> TwoPaidAsync()
    {
        var first = await _world.PaidPreOrderAsync(4m);
        var second = await _world.PaidPreOrderAsync(3m);
        _world.Campaign.Status = PreOrderRules.Closed;
        return (first, second);
    }

    [Fact(DisplayName = "[UC-FAR-05] A batch of a season with a campaign is kept for the pre-orders, off sale")]
    public void Hold_NewBatch_KeptOffSale()
    {
        var batch = HeldBatch(10m);

        Assert.Equal((0m, 10m, 100L), (batch.AvailableQuantity, batch.PreOrderHeldQuantity, batch.PreOrderCampaignId!.Value));
    }

    [Fact(DisplayName = "[UC-FAR-05] After the Farmer opened the stock, new batches are ordinary stock")]
    public void Hold_AfterRelease_NotHeld()
    {
        _world.Campaign.StockReleasedAt = PreOrderWorld.T0.UtcDateTime;

        var batch = HeldBatch(10m);

        Assert.Equal((10m, 0m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity));
    }

    [Theory(DisplayName = "[BR-PRE-09] A batch that would not stay fresh even if shipped today is not kept")]
    [InlineData("2026-12-10", false)]   // 04/12 + 2 days shipping + 5 days shelf life = 11/12
    [InlineData("2026-12-11", true)]
    public async Task TryHold_ByShelfLife(string expires, bool kept)
    {
        var batch = new HarvestBatch
        {
            HarvestBatchId = 950, ProductId = 20, CropSeasonId = 40, BatchCode = "B950", Status = "Available",
            ActualHarvestDate = new DateOnly(2026, 12, 1), ExpirationDate = DateOnly.Parse(expires),
            HarvestYield = 10m, AvailableQuantity = 10m
        };
        _world.Store.Batches.Add(batch);

        var (campaign, held) = await new PreOrderStockHold(_world.Store)
            .TryHoldAsync(batch, new DateOnly(2026, 12, 4), default);

        Assert.Equal((100L, kept, kept ? 0m : 10m), (campaign!.PreOrderCampaignId, held, batch.AvailableQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-05] A Draft or cancelled campaign does not keep the harvest")]
    public void Hold_DraftCampaign_NotHeld()
    {
        _world.Campaign.Status = PreOrderRules.Draft;

        var batch = HeldBatch(10m);

        Assert.Equal(10m, batch.AvailableQuantity);
    }

    [Fact(DisplayName = "[BR-PRE-04] Allocation takes the kept quantity; the rest stays kept")]
    public async Task Allocate_FromHold()
    {
        await TwoPaidAsync();
        var batch = HeldBatch(10m);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((0m, 3m, 7m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity, batch.ReservedQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-05] Preview counts the kept quantity")]
    public async Task Preview_CountsHold()
    {
        await TwoPaidAsync();
        HeldBatch(5m);

        var preview = (await _world.Farmer().AllocationPreviewAsync(100, default)).Value!;

        Assert.Equal((5m, 5m), (preview.AvailableQuantity, preview.Batches.Single().HeldQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-05] Open for sale is refused while a paid pre-order still waits")]
    public async Task Release_Waiting_Refused()
    {
        await TwoPaidAsync();
        var batch = HeldBatch(5m);
        await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        var result = await _world.Farmer().ReleaseStockAsync(100, new PreOrderReleaseStockRequest(null), default);

        Assert.Equal("PREORDERS_WAITING", result.Error?.Code);
        Assert.Equal((0m, 1m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-05] Open for sale is refused while the campaign still sells")]
    public async Task Release_Active_Refused()
    {
        HeldBatch(5m);

        var result = await _world.Farmer().ReleaseStockAsync(100, new PreOrderReleaseStockRequest(null), default);

        Assert.Equal("CAMPAIGN_NOT_CLOSED", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] After serving every pre-order the rest goes on sale")]
    public async Task Release_AllServed_Opens()
    {
        await TwoPaidAsync();
        var batch = HeldBatch(10m);
        await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(false, null), default);

        var result = await _world.Farmer().ReleaseStockAsync(100, new PreOrderReleaseStockRequest(null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((3m, 0m, 7m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity, batch.ReservedQuantity));
        Assert.NotNull(_world.Campaign.StockReleasedAt);
        Assert.DoesNotContain("releaseStock", result.Value!.Campaign.Actions);
        var again = await _world.Farmer().ReleaseStockAsync(100, new PreOrderReleaseStockRequest(null), default);
        Assert.Equal("STOCK_RELEASED", again.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] Cancelling the campaign puts the kept harvest on sale")]
    public async Task Cancel_ReleasesHold()
    {
        await _world.PaidPreOrderAsync(4m);
        var batch = HeldBatch(10m);

        var result = await _world.Farmer().CancelAsync(100,
            new PreOrderCampaignCancelRequest("Thời tiết xấu, vườn mất mùa toàn bộ", null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((10m, 0m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity));
    }

    [Fact(DisplayName = "[JOB-14] A completed campaign puts what is still kept on sale")]
    public async Task Lifecycle_Completed_ReleasesHold()
    {
        var order = await _world.PaidPreOrderAsync(4m);
        var batch = HeldBatch(10m);
        _world.Campaign.Status = PreOrderRules.Fulfilling;
        order.SellerOrders.Single().Status = "Completed";

        await new PreOrderLifecycleService(_world.Store, _world.UnitOfWork, _world.Clock).RunAsync(default);

        Assert.Equal((10m, 0m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-04] Recalculating a kept batch keeps it off sale")]
    public void CalculateAvailable_KeepsHold()
    {
        var batch = HeldBatch(10m);

        batch.CalculateAvailable(-2m, 0m, 0m);

        Assert.Equal((0m, 8m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity));
    }

    [Fact(DisplayName = "[UC-FAR-05] Pre-orders list shows the earliest payment first with its queue position")]
    public async Task List_EarliestPaymentFirst()
    {
        var (first, second) = await TwoPaidAsync();
        first.PaymentTransactions.Single().PaidAt = PreOrderWorld.T0.UtcDateTime.AddHours(2);
        second.PaymentTransactions.Single().PaidAt = PreOrderWorld.T0.UtcDateTime.AddHours(1);

        var page = (await _world.Farmer().ListPreOrdersAsync(new FarmerPreOrderQuery(null, null, null), default)).Value!;

        Assert.Equal([(second.OrderId, (int?)1), (first.OrderId, 2)], page.Items.Select(x => (x.OrderId, x.QueuePosition)));
    }
}

/// <summary>UC-FAR-05 allocate one pre-order at a time (Farmer's choice; the list shows the earliest payment first).</summary>
public sealed class PreOrderAllocateOrderTests
{
    private readonly PreOrderWorld _world = new();

    private HarvestBatch HeldBatch(decimal quantity, long id = 900)
    {
        var batch = new HarvestBatch
        {
            HarvestBatchId = id, ProductId = 20, CropSeasonId = 40, BatchCode = $"B{id}", Status = "Available",
            ActualHarvestDate = new DateOnly(2026, 12, 1), StockEnteredAt = PreOrderWorld.T0.UtcDateTime.AddDays(-1),
            HarvestYield = quantity, AvailableQuantity = quantity
        };
        _world.Store.Batches.Add(batch);
        new PreOrderStockHold(_world.Store).HoldAsync(batch, default).GetAwaiter().GetResult();
        return batch;
    }

    private async Task<(Order First, Order Second)> TwoPaidAsync()
    {
        var first = await _world.PaidPreOrderAsync(4m);
        var second = await _world.PaidPreOrderAsync(3m);
        _world.Campaign.Status = PreOrderRules.Closed;
        return (first, second);
    }

    private static PreOrderAllocateRequest Normal => new(false, null);
    private static PreOrderAllocateRequest Last => new(true, null);

    [Fact(DisplayName = "[UC-FAR-05] Enough stock: the chosen pre-order goes straight to Ready to Ship")]
    public async Task Enough_ReadyToShip()
    {
        var (first, second) = await TwoPaidAsync();
        var batch = HeldBatch(10m);

        var result = await _world.Farmer().AllocateOrderAsync(100, second.OrderId, Normal, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((PreOrderAllocation.ReadyToShip, "Processing", PreOrderRules.AwaitingHarvest),
            (second.SellerOrders.Single().Status, second.OrderStatus, first.OrderStatus));
        Assert.Equal((7m, 3m), (batch.PreOrderHeldQuantity, batch.ReservedQuantity));
        Assert.Contains(_world.Store.Notifications, x => x.UserId == second.BuyerUserId && x.Content!.Contains("chuẩn bị giao"));
        Assert.Equal(PreOrderRules.Fulfilling, _world.Campaign.Status);
    }

    [Fact(DisplayName = "[UC-FAR-05] Not enough stock without Last harvest is refused with stock/need")]
    public async Task NotEnough_Refused()
    {
        var (first, _) = await TwoPaidAsync();
        HeldBatch(3m);

        var result = await _world.Farmer().AllocateOrderAsync(100, first.OrderId, Normal, default);

        Assert.Equal("NOT_ENOUGH_HARVEST", result.Error?.Code);
        Assert.Contains("3/4", result.Error!.Message);
        Assert.Equal(PreOrderRules.AwaitingHarvest, first.OrderStatus);
    }

    [Fact(DisplayName = "[UC-FAR-05] Last harvest: partial delivery, shortfall refunded, other waiting pre-orders cancelled")]
    public async Task Last_PartialAndOthersCancelled()
    {
        var (first, second) = await TwoPaidAsync();
        var batch = HeldBatch(3m);

        var result = await _world.Farmer().AllocateOrderAsync(100, first.OrderId, Last, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var item = first.SellerOrders.Single().OrderItems.Single();
        Assert.Equal((3m, PreOrderAllocation.ReadyToShip), (item.Quantity, first.SellerOrders.Single().Status));
        Assert.Equal(50_000m, first.PaymentTransactions.Single().RefundTransactions.Single().Amount);
        Assert.Equal("Cancelled", second.OrderStatus);
        Assert.NotNull(_world.Campaign.StockReleasedAt);
        Assert.Equal((0m, 0m, 3m), (batch.AvailableQuantity, batch.PreOrderHeldQuantity, batch.ReservedQuantity));
        Assert.Contains(_world.Store.Notifications, x => x.UserId == first.BuyerUserId && x.Content!.Contains("xin lỗi"));
    }

    [Fact(DisplayName = "[UC-FAR-05] A pre-order already allocated cannot be allocated again")]
    public async Task AlreadyAllocated_Refused()
    {
        var (first, _) = await TwoPaidAsync();
        HeldBatch(10m);
        await _world.Farmer().AllocateOrderAsync(100, first.OrderId, Normal, default);

        var again = await _world.Farmer().AllocateOrderAsync(100, first.OrderId, Normal, default);

        Assert.Equal("NOT_WAITING", again.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] Preview lists waiting pre-orders, earliest payment first")]
    public async Task Preview_Queue()
    {
        var (first, second) = await TwoPaidAsync();
        first.PaymentTransactions.Single().PaidAt = PreOrderWorld.T0.UtcDateTime.AddHours(2);
        second.PaymentTransactions.Single().PaidAt = PreOrderWorld.T0.UtcDateTime.AddHours(1);
        HeldBatch(5m);

        var preview = (await _world.Farmer().AllocationPreviewAsync(100, default)).Value!;

        Assert.Equal([(second.OrderId, 1), (first.OrderId, 2)], preview.Queue!.Select(x => (x.OrderId, x.Position)));
    }
    [Fact(DisplayName = "[UC-FAR-05] The queue number stays the payment order after an earlier pre-order is allocated")]
    public async Task Preview_KeepsPaymentNumber()
    {
        var (first, second) = await TwoPaidAsync();
        HeldBatch(10m);
        await _world.Farmer().AllocateOrderAsync(100, first.OrderId, Normal, default);

        var preview = (await _world.Farmer().AllocationPreviewAsync(100, default)).Value!;

        Assert.Equal([(second.OrderId, 2)], preview.Queue!.Select(x => (x.OrderId, x.Position)));
    }
}

/// <summary>UC-FAR-05 / UC-RC-09 late pre-orders: keep for the order, late choices, late-delivery proposal, settlement.</summary>
public sealed class PreOrderLateTests
{
    private readonly PreOrderWorld _world = new();
    private static readonly DateTimeOffset LateDay = new(2027, 1, 28, 3, 0, 0, TimeSpan.Zero);   // day after Giao đến (27/01)
    private static readonly DateOnly Promised = new(2027, 1, 29);

    private HarvestBatch HeldBatch(decimal quantity, long id = 900, DateOnly? expires = null)
    {
        var batch = new HarvestBatch
        {
            HarvestBatchId = id, ProductId = 20, CropSeasonId = 40, BatchCode = $"B{id}", Status = "Available",
            ActualHarvestDate = new DateOnly(2026, 12, 1), StockEnteredAt = PreOrderWorld.T0.UtcDateTime.AddDays(-1),
            HarvestYield = quantity, AvailableQuantity = quantity, ExpirationDate = expires
        };
        _world.Store.Batches.Add(batch);
        new PreOrderStockHold(_world.Store).HoldAsync(batch, default).GetAwaiter().GetResult();
        return batch;
    }

    private async Task<(Order First, Order Second)> TwoPaidAsync()
    {
        var first = await _world.PaidPreOrderAsync(4m);
        var second = await _world.PaidPreOrderAsync(3m);
        _world.Campaign.Status = PreOrderRules.Closed;
        return (first, second);
    }

    /// <summary>Two paid pre-orders (4 then 3), 3 kept for the first inside the window, then the day after Giao đến.</summary>
    private async Task<(Order First, Order Second, HarvestBatch Batch)> KeptThenLateAsync()
    {
        var (first, second) = await TwoPaidAsync();
        var batch = HeldBatch(3m);
        var keep = await _world.Farmer().KeepAsync(100, first.OrderId, new PreOrderKeepRequest(null), default);
        Assert.True(keep.IsSuccess, keep.Error?.Message);
        _world.Clock.Now = LateDay;
        return (first, second, batch);
    }

    private async Task<(Order First, Order Second, HarvestBatch Batch)> ProposedAsync()
    {
        var (first, second, batch) = await KeptThenLateAsync();
        var result = await _world.Farmer().ProposeAsync(100, first.OrderId,
            new PreOrderProposeRequest(Promised, "Mưa lớn, dâu chín chậm", null), default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return (first, second, batch);
    }

    private PreOrderLifecycleService Job() => new(_world.Store, _world.UnitOfWork, _world.Clock);
    private static PreOrderProposalReplyRequest Reply(string choice) => new(choice);
    private static OrderItem Item(Order order) => order.SellerOrders.Single().OrderItems.Single();

    [Fact(DisplayName = "[BR-PRE-07] The delivery window is at most 3 days")]
    public async Task Window_MaxThreeDays()
    {
        _world.Campaign.Status = PreOrderRules.Cancelled;
        var request = new PreOrderCampaignSaveRequest("Xoài Tết 2027", 20, 40, 50_000m, 400m, 10m, PreOrderWorld.Today,
            new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 25), new DateOnly(2027, 1, 28), true, null);

        var result = await _world.Farmer().SaveAsync(null, request, default);

        Assert.Contains("deliveryTo", result.Error!.Fields!.Keys);
    }

    [Theory(DisplayName = "[BR-PRE-09] A batch is fresh enough when it still has 5 days after 2 days of delivery")]
    [InlineData("2027-02-03", true)]
    [InlineData("2027-02-02", false)]
    public void FreshEnough_Rule(string expires, bool fresh)
    {
        var batch = new HarvestBatch { ExpirationDate = DateOnly.Parse(expires) };

        Assert.Equal(fresh, PreOrderRules.FreshEnough(batch, new DateOnly(2027, 1, 27)));
    }

    [Fact(DisplayName = "[UC-FAR-05] Keep for the order inside the window: no notice; the rest is allocated later, one shipment")]
    public async Task Keep_ThenAllocateRest()
    {
        var (first, _) = await TwoPaidAsync();
        var batch = HeldBatch(3m);
        var notices = _world.Store.Notifications.Count;

        var keep = await _world.Farmer().KeepAsync(100, first.OrderId, new PreOrderKeepRequest(null), default);
        HeldBatch(1m, 901);
        var allocate = await _world.Farmer().AllocateOrderAsync(100, first.OrderId, new PreOrderAllocateRequest(false, null), default);

        Assert.True(keep.IsSuccess, keep.Error?.Message);
        Assert.True(allocate.IsSuccess, allocate.Error?.Message);
        Assert.Equal(notices + 2, _world.Store.Notifications.Count);   // only the "ready to ship" notice (in-app + email)
        Assert.Equal((4m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
        Assert.Equal((0m, 3m), (batch.PreOrderHeldQuantity, batch.ReservedQuantity));
    }

    [Fact(DisplayName = "[BR-PRE-09] A batch that would arrive with less than 5 days of shelf life is not kept")]
    public async Task Keep_StaleBatch_Refused()
    {
        var (first, _) = await TwoPaidAsync();
        HeldBatch(3m, expires: new DateOnly(2027, 2, 2));   // Giao đến 27/01 + 2 + 5 = 03/02

        var keep = await _world.Farmer().KeepAsync(100, first.OrderId, new PreOrderKeepRequest(null), default);

        Assert.Equal("KEEP_NOT_NEEDED", keep.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-09] A customer cancelling inside the window gives the part kept back to the hold")]
    public async Task CancelInWindow_ReturnsKept()
    {
        var (first, _) = await TwoPaidAsync();
        var batch = HeldBatch(3m);
        await _world.Farmer().KeepAsync(100, first.OrderId, new PreOrderKeepRequest(null), default);

        var result = await _world.Customer().CancelAsync(first.OrderId, new CancelPreOrderRequest(true, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((3m, 0m), (batch.PreOrderHeldQuantity, batch.ReservedQuantity));
    }

    [Fact(DisplayName = "[JOB-15] On Giao đến the Farmer is reminded once")]
    public async Task LastDay_FarmerReminded()
    {
        await TwoPaidAsync();
        _world.Clock.Now = new DateTimeOffset(2027, 1, 27, 3, 0, 0, TimeSpan.Zero);

        await Job().RunAsync(default);
        await Job().RunAsync(default);

        Assert.Single(_world.Store.Notifications, x => x.PayloadJson == "preorder-lastday:100:20270127");
    }

    [Fact(DisplayName = "[UC-RC-09] Late: the customer may take the part kept now (shortfall refunded)")]
    public async Task Late_TakePartial()
    {
        var (first, _, _) = await KeptThenLateAsync();
        var mine = (await _world.Customer().MineAsync(default)).Value!.Single(x => x.OrderId == first.OrderId);

        var reply = await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalPartial), default);

        Assert.Equal((true, false, 3m, 50_000m), (mine.LateChoice, mine.CanCancel, mine.KeptQuantity, mine.PartialRefund));
        Assert.True(reply.IsSuccess, reply.Error?.Message);
        Assert.Equal((3m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
        Assert.Equal(50_000m, first.PaymentTransactions.Single().RefundTransactions.Single().Amount);
    }

    [Fact(DisplayName = "[UC-RC-09] Late: the customer may cancel with 100% refund; nothing kept means no partial option")]
    public async Task Late_Cancel_And_NoPartialWithoutKept()
    {
        var (_, second, _) = await KeptThenLateAsync();

        var partial = await _world.Customer().ReplyProposalAsync(second.OrderId, Reply(PreOrderRules.ProposalPartial), default);
        var cancel = await _world.Customer().ReplyProposalAsync(second.OrderId, Reply(PreOrderRules.ProposalCancel), default);

        Assert.Equal("PROPOSAL_CLOSED", partial.Error?.Code);
        Assert.True(cancel.IsSuccess, cancel.Error?.Message);
        Assert.Equal(second.FinalAmount, second.PaymentTransactions.Single().RefundTransactions.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "[UC-RC-09] Before the window ends there are no late choices")]
    public async Task NotLate_NoChoices()
    {
        var (first, _) = await TwoPaidAsync();

        var reply = await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalCancel), default);

        Assert.Equal("PROPOSAL_CLOSED", reply.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] Late-delivery proposal: only when late, promised day up to Giao đến + 3, customer told")]
    public async Task Propose_Rules()
    {
        var (first, _) = await TwoPaidAsync();
        HeldBatch(3m);
        var farmer = _world.Farmer();

        var early = await farmer.ProposeAsync(100, first.OrderId, new PreOrderProposeRequest(Promised, null, null), default);
        _world.Clock.Now = LateDay;
        var tooLate = await farmer.ProposeAsync(100, first.OrderId,
            new PreOrderProposeRequest(new DateOnly(2027, 1, 31), null, null), default);
        var ok = await farmer.ProposeAsync(100, first.OrderId, new PreOrderProposeRequest(Promised, "Mưa lớn", null), default);

        Assert.Equal(("NOT_LATE", "INVALID_DATE"), (early.Error?.Code, tooLate.Error?.Code));
        Assert.True(ok.IsSuccess, ok.Error?.Message);
        var reservation = Item(first).PreOrderReservation!;
        Assert.Equal((PreOrderRules.ProposalPending, 3m), (reservation.ProposalDecision!, reservation.ProposedQuantity!.Value));
        Assert.Contains(_world.Store.Notifications, x => x.UserId == first.BuyerUserId && x.RelatedRecordType == "PreOrder"
            && x.Content.Contains("chậm 2 ngày") && x.Content.Contains("3/4"));
    }

    [Fact(DisplayName = "[UC-RC-09] Customer waits on the proposal: the rest is allocated later, one shipment")]
    public async Task Proposal_Wait_ThenAllocateRest()
    {
        var (first, _, _) = await ProposedAsync();

        var reply = await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalWait), default);
        var again = await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalWait), default);
        HeldBatch(1m, 901);
        var allocate = await _world.Farmer().AllocateOrderAsync(100, first.OrderId, new PreOrderAllocateRequest(false, null), default);

        Assert.True(reply.IsSuccess, reply.Error?.Message);
        Assert.Equal("PROPOSAL_CLOSED", again.Error?.Code);
        Assert.True(allocate.IsSuccess, allocate.Error?.Message);
        Assert.Equal((4m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
        Assert.Empty(first.PaymentTransactions.Single().RefundTransactions);
    }

    [Fact(DisplayName = "[UC-RC-09] Customer cancels on the proposal: 100% refund and the part kept goes back to the hold")]
    public async Task Proposal_Cancel()
    {
        var (first, _, batch) = await ProposedAsync();

        var reply = await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalCancel), default);

        Assert.True(reply.IsSuccess, reply.Error?.Message);
        Assert.Equal("Cancelled", first.OrderStatus);
        Assert.Equal((3m, 0m), (batch.PreOrderHeldQuantity, batch.ReservedQuantity));
    }

    [Fact(DisplayName = "[JOB-15] No answer within 24 hours: the part kept ships, shortfall refunded")]
    public async Task Proposal_Unanswered_Settled()
    {
        var (first, _, _) = await ProposedAsync();
        _world.Clock.Now = LateDay.AddHours(PreOrderRules.ProposalReplyHours + 1);

        await Job().RunAsync(default);

        Assert.Equal((3m, PreOrderRules.ProposalPartial), (Item(first).Quantity, Item(first).PreOrderReservation!.ProposalDecision!));
        Assert.Equal(PreOrderAllocation.ReadyToShip, first.SellerOrders.Single().Status);
    }

    [Fact(DisplayName = "[JOB-15] Promised day passed while waiting: the part kept ships, shortfall refunded")]
    public async Task Proposal_PromisedPassed_Settled()
    {
        var (first, _, _) = await ProposedAsync();
        await _world.Customer().ReplyProposalAsync(first.OrderId, Reply(PreOrderRules.ProposalWait), default);
        _world.Clock.Now = new DateTimeOffset(2027, 1, 29, 3, 0, 0, TimeSpan.Zero);
        await Job().RunAsync(default);
        Assert.Equal(PreOrderRules.AwaitingHarvest, first.OrderStatus);

        _world.Clock.Now = new DateTimeOffset(2027, 1, 30, 3, 0, 0, TimeSpan.Zero);
        await Job().RunAsync(default);

        Assert.Equal((3m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
    }

    [Fact(DisplayName = "[BR-PRE-08] After Giao đến + 3: part kept ships (shortfall refunded), nothing kept is cancelled 100%")]
    public async Task HardDeadline_Settles()
    {
        var (first, second, _) = await KeptThenLateAsync();
        await Job().RunAsync(default);
        Assert.Contains(_world.Store.Notifications, x => x.PayloadJson == $"preorder-late:{second.OrderId}:InApp");

        _world.Clock.Now = new DateTimeOffset(2027, 1, 31, 3, 0, 0, TimeSpan.Zero);
        await Job().RunAsync(default);

        Assert.Equal((3m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
        Assert.Equal("Cancelled", second.OrderStatus);
        Assert.Equal(second.FinalAmount, second.PaymentTransactions.Single().RefundTransactions.Sum(x => x.Amount));
    }

    [Fact(DisplayName = "[UC-FAR-05] Open for sale stays blocked while a late pre-order waits")]
    public async Task Release_BlockedWhileWaiting()
    {
        await ProposedAsync();

        var result = await _world.Farmer().ReleaseStockAsync(100, new PreOrderReleaseStockRequest(null), default);

        Assert.Equal("PREORDERS_WAITING", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-FAR-05] Last harvest for the whole campaign: payment order, kept part delivered, others cancelled, hold ends")]
    public async Task LastHarvest_Campaign()
    {
        var (first, second) = await TwoPaidAsync();
        HeldBatch(3m);
        await _world.Farmer().KeepAsync(100, first.OrderId, new PreOrderKeepRequest(null), default);
        HeldBatch(2m, 901);

        var result = await _world.Farmer().AllocateAsync(100, new PreOrderAllocateRequest(true, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal((4m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
        Assert.Equal((1m, PreOrderAllocation.ReadyToShip), (Item(second).Quantity, second.SellerOrders.Single().Status));
        Assert.NotNull(_world.Campaign.StockReleasedAt);
    }

    [Fact(DisplayName = "[UC-FAR-05] Last harvest on another pre-order delivers the part kept for a waiting customer")]
    public async Task LastHarvest_ServesKeptPart()
    {
        var (first, second, _) = await KeptThenLateAsync();

        var result = await _world.Farmer().AllocateOrderAsync(100, second.OrderId, new PreOrderAllocateRequest(true, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("Cancelled", second.OrderStatus);
        Assert.Equal((3m, PreOrderAllocation.ReadyToShip), (Item(first).Quantity, first.SellerOrders.Single().Status));
    }
}
