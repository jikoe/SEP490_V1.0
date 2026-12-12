using System.Net;
using System.Net.Http.Json;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using AgriSustain.IntegrationTests.UseCaseApi;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.DuIT;

/// <summary>
/// Shared seed for the UC-FAR-05 / UC-RC-09 pre-order API tests: one approved product of Farm A with no ordinary
/// stock (retail 100,000 VND/kg), its Growing season (harvest 20/11/2026, 1,000 kg) and helpers that insert a
/// campaign and paid pre-orders straight into SQL. Clock: 27/10/2026 08:00 in Viet Nam (DuApiHost.T0).
/// </summary>
public abstract class PreOrderApiTestBase : IAsyncLifetime
{
    internal static readonly DateTime Now = DuApiHost.T0.UtcDateTime;
    internal static DateOnly D(int month, int day) => new(2026, month, day);
    internal const decimal Price = 80_000m;
    internal const decimal Fee = 20_000m;

    private protected DuApiHost Api = null!;
    private protected long ProductId, SeasonId;

    public async Task InitializeAsync()
    {
        Api = await DuApiHost.StartAsync();
        await using var db = Api.Open();
        var product = new Product
        {
            CategoryId = Api.CategoryId, FarmerProfileId = Api.FarmAId, ProductName = "Sầu riêng Ri6", Unit = "kg",
            OriginProvince = "Đắk Lắk", BaseRetailPrice = 100_000, ApprovalStatus = "Approved", IsPublished = true,
            CreatedAt = Now.AddDays(-20)
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var season = new CropSeason
        {
            FarmerProfileId = Api.FarmAId, ProductId = product.ProductId, SeasonName = "Vụ sầu riêng 2026",
            CropVariety = "Ri6", CultivatedArea = 3, PlantingDate = D(1, 10), EstimatedHarvestDate = D(11, 20),
            EstimatedYield = 1000, Status = "Growing", YieldUnit = "kg"
        };
        db.CropSeasons.Add(season);
        await db.SaveChangesAsync();
        (ProductId, SeasonId) = (product.ProductId, season.CropSeasonId);
    }

    public async Task DisposeAsync() => await Api.DisposeAsync();

    /// <summary>Inserts a campaign at 80,000 VND/kg.</summary>
    private protected async Task<long> CampaignAsync(string status, DateOnly start, DateOnly cutOff, DateOnly from,
        DateOnly to, decimal target = 100, decimal committed = 0, decimal? max = 10, DateTime? rescheduledAt = null,
        long? productId = null, long? seasonId = null)
    {
        await using var db = Api.Open();
        var campaign = new PreOrderCampaign
        {
            ProductId = productId ?? ProductId, CropSeasonId = seasonId ?? SeasonId, CampaignName = "Đặt trước sầu riêng Ri6",
            StartDate = start.ToDateTime(TimeOnly.MinValue), EndDate = cutOff.ToDateTime(TimeOnly.MinValue),
            TargetYield = target, CommittedYield = committed, DepositPercentage = 100, PreOrderPrice = Price,
            Status = status, MaxPerCustomer = max, DeliveryFrom = from, DeliveryTo = to, CreatedAt = Now.AddDays(-12),
            RescheduledAt = rescheduledAt,
            RescheduleReason = rescheduledAt is null ? null : "Mưa kéo dài nên trái chín chậm hơn dự kiến"
        };
        db.PreOrderCampaigns.Add(campaign);
        await db.SaveChangesAsync();
        return campaign.PreOrderCampaignId;
    }

    /// <summary>
    /// Inserts a pre-order of <paramref name="quantity"/> kg paid by SePay (goods 80,000/kg + 20,000 delivery fee).
    /// AwaitingHarvest orders have a Confirmed reservation; any other status stands for an order already allocated.
    /// </summary>
    private protected async Task<long> PreOrderAsync(long campaignId, long buyerId, decimal quantity,
        string status = "AwaitingHarvest", DateTime? placedAt = null, string? proposal = null,
        DateTime? proposedAt = null, DateOnly? proposedDate = null)
    {
        var placed = placedAt ?? Now.AddDays(-3);
        var goods = Price * quantity;
        var code = "PRE-IT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var waiting = status == "AwaitingHarvest";
        var order = new Order
        {
            BuyerUserId = buyerId, OrderCode = code, OrderType = "PreOrder", IsPreOrder = true, OrderDate = placed,
            ShippingAddress = "12 Ngõ 5, Phường Quỳnh Lôi, Quận Hai Bà Trưng, Hà Nội", OrderStatus = status,
            RecipientNameSnapshot = "Khách hàng", RecipientPhoneSnapshot = "0912000001",
            CheckoutRequestKey = Guid.NewGuid().ToString("D"), DeliveryMethod = "Standard", PaymentMethod = "SePay",
            TotalAmount = goods, DeliveryFee = Fee, FinalAmount = goods + Fee
        };
        var seller = new SellerOrder
        {
            FarmerProfileId = Api.FarmAId, SellerOrderCode = code + "-1", Subtotal = goods, DeliveryFee = Fee,
            FinalAmount = goods + Fee, Status = status
        };
        var item = new OrderItem
        {
            ProductId = ProductId, PreOrderCampaignId = campaignId, ProductNameSnapshot = "Sầu riêng Ri6",
            Quantity = quantity, UnitSnapshot = "kg", UnitPriceSnapshot = Price, SubTotal = goods,
            ItemStatus = waiting ? "PreOrdered" : status
        };
        item.PreOrderReservation = new PreOrderReservation
        {
            PreOrderCampaignId = campaignId, Quantity = quantity, ReservationStatus = waiting ? "Confirmed" : "Allocated",
            ExpiresAt = placed.AddMinutes(15), CreatedAt = placed, PriceSnapshot = Price, DepositPercentageSnapshot = 100,
            UnitSnapshot = "kg", EstimatedHarvestDateSnapshot = D(11, 20), RequestKey = "preorder:" + code,
            ProposalDecision = proposal, ProposedAt = proposedAt, ProposedDeliveryDate = proposedDate,
            ProposedQuantity = proposal is null ? null : 0
        };
        seller.OrderItems.Add(item);
        order.SellerOrders.Add(seller);
        order.PaymentTransactions.Add(new PaymentTransaction
        {
            TransactionCode = "PAY-" + code, GatewayProvider = "SePay", Amount = goods + Fee, PaymentType = "VietQR",
            PaymentStatus = "Success", PaymentPurpose = "Order", RequestedAt = placed, PaidAt = placed.AddMinutes(2),
            RequestKey = "pay-" + code
        });
        await using var db = Api.Open();
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.OrderId;
    }

    private protected async Task<(PreOrderCampaign Campaign, List<Order> Orders, List<RefundTransaction> Refunds)>
        ReadAsync(long campaignId)
    {
        await using var db = Api.Open();
        var campaign = await db.PreOrderCampaigns.AsNoTracking().SingleAsync(x => x.PreOrderCampaignId == campaignId);
        var orders = await db.Orders.AsNoTracking()
            .Include(x => x.SellerOrders).ThenInclude(x => x.OrderItems).ThenInclude(x => x.PreOrderReservation)
            .Where(x => x.SellerOrders.Any(s => s.OrderItems.Any(i => i.PreOrderCampaignId == campaignId)))
            .OrderBy(x => x.OrderId).ToListAsync();
        var orderIds = orders.Select(x => x.OrderId).ToList();
        var refunds = await db.RefundTransactions.AsNoTracking()
            .Where(x => orderIds.Contains(x.PaymentTransaction.OrderId!.Value)).ToListAsync();
        return (campaign, orders, refunds);
    }

    private protected static PreOrderReservation Reservation(Order order) =>
        order.SellerOrders.SelectMany(x => x.OrderItems).Single().PreOrderReservation!;
}

/// <summary>UC-FAR-05 Manage Pre-Order Campaign: close, reschedule, cancel, release stock, late proposal and create
/// validation through the farmer API against SQL Server.</summary>
[Trait("Layer", "SqlIntegration"), Trait("UseCase", "UC-FAR-05")]
public sealed class PreOrderCampaignApiTests : PreOrderApiTestBase
{
    private const string Base = "api/farmer/preorder-campaigns";
    private const string RescheduleReason = "Mưa lớn kéo dài làm trái chín chậm hơn dự kiến";
    private const string CancelReason = "Sâu bệnh phá hoại vườn, không đủ sản lượng để giao";

    private Task<long> ActiveAsync(decimal committed = 0) =>
        CampaignAsync("Active", D(10, 20), D(11, 10), D(11, 20), D(11, 22), committed: committed);

    private Task<long> ClosedAsync(DateOnly? from = null, DateOnly? to = null) =>
        CampaignAsync("Closed", D(10, 1), D(10, 15), from ?? D(11, 20), to ?? D(11, 22), committed: 2);

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #09] Close early stops an Active campaign (MSG207) and stores Closed")]
    public async Task Close_Active_Closed()
    {
        var id = await ActiveAsync();

        var json = await ApiAssert.Status(await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/close", new { version = (string?)null }),
            HttpStatusCode.OK);

        Assert.StartsWith("MSG207", json.GetProperty("message").GetString());
        var (campaign, _, _) = await ReadAsync(id);
        Assert.Equal(("Closed", Now), (campaign.Status, campaign.UpdatedAt!.Value));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #10] Close early on a Draft campaign is refused and nothing changes")]
    public async Task Close_Draft_Refused()
    {
        var id = await CampaignAsync("Draft", D(11, 1), D(11, 10), D(11, 20), D(11, 22));

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/close", new { version = (string?)null });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "CAMPAIGN_NOT_ACTIVE");
        Assert.Equal("Draft", (await ReadAsync(id)).Campaign.Status);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #11] Reschedule moves the window, sets RescheduledAt and notifies the paid customer (MSG201)")]
    public async Task Reschedule_Valid_NotifiesCustomer()
    {
        var id = await ActiveAsync(committed: 2);
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2);

        var json = await ApiAssert.Status(await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/reschedule",
            new { deliveryFrom = D(11, 23), deliveryTo = D(11, 25), reason = RescheduleReason, version = (string?)null }),
            HttpStatusCode.OK);

        Assert.StartsWith("MSG201", json.GetProperty("message").GetString());
        Assert.Equal(1, json.GetProperty("affectedOrders").GetInt32());
        var (campaign, orders, _) = await ReadAsync(id);
        Assert.Equal((D(11, 23), D(11, 25), Now, RescheduleReason),
            (campaign.DeliveryFrom!.Value, campaign.DeliveryTo!.Value, campaign.RescheduledAt!.Value, campaign.RescheduleReason));
        Assert.Equal(new DateTime(2026, 11, 25), Assert.Single(orders).ExpectedDeliveryDate!.Value);
        await using var db = Api.Open();
        Assert.True(await db.Notifications.AnyAsync(x => x.UserId == Api.CustomerId
            && x.PayloadJson == $"preorder-reschedule:{id}:{orderId}:InApp"));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #12] A second reschedule is refused with MSG202 and the window is kept")]
    public async Task Reschedule_Twice_Msg202()
    {
        var id = await CampaignAsync("Active", D(10, 20), D(11, 10), D(11, 20), D(11, 22), rescheduledAt: Now.AddDays(-2));

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/reschedule",
            new { deliveryFrom = D(11, 24), deliveryTo = D(11, 26), reason = RescheduleReason, version = (string?)null });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "MSG202");
        var campaign = (await ReadAsync(id)).Campaign;
        Assert.Equal((D(11, 20), D(11, 22)), (campaign.DeliveryFrom!.Value, campaign.DeliveryTo!.Value));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #13] Reschedule to a window that does not end later is refused with MSG199")]
    public async Task Reschedule_NotLater_Msg199()
    {
        var id = await ActiveAsync();

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/reschedule",
            new { deliveryFrom = D(11, 20), deliveryTo = D(11, 22), reason = RescheduleReason, version = (string?)null });

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "MSG199");
        ApiAssert.HasFieldError(problem, "deliveryTo");
        Assert.Null((await ReadAsync(id)).Campaign.RescheduledAt);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #14] Reschedule with a reason shorter than 20 characters is refused")]
    public async Task Reschedule_ShortReason_Validation()
    {
        var id = await ActiveAsync();

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/reschedule",
            new { deliveryFrom = D(11, 23), deliveryTo = D(11, 25), reason = "Trời mưa", version = (string?)null });

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "VALIDATION");
        ApiAssert.HasFieldError(problem, "reason");
        Assert.Null((await ReadAsync(id)).Campaign.RescheduledAt);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #15] Cancel campaign cancels the paid pre-order with a 100% Pending refund (MSG204)")]
    public async Task Cancel_PaidOrder_FullRefund()
    {
        var id = await ActiveAsync(committed: 2);
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2);

        var json = await ApiAssert.Status(await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/cancel",
            new { reason = CancelReason, version = (string?)null }), HttpStatusCode.OK);

        Assert.StartsWith("MSG204", json.GetProperty("message").GetString());
        Assert.Equal(1, json.GetProperty("affectedOrders").GetInt32());
        var (campaign, orders, refunds) = await ReadAsync(id);
        Assert.Equal(("Cancelled", CancelReason, 0m), (campaign.Status, campaign.CancelReason, campaign.CommittedYield));
        var order = Assert.Single(orders);
        Assert.Equal((orderId, "Cancelled", "Cancelled"), (order.OrderId, order.OrderStatus, Reservation(order).ReservationStatus));
        var refund = Assert.Single(refunds);
        Assert.Equal((180_000m, RefundTransaction.StatusPending), (refund.Amount, refund.RefundStatus));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #16] Cancel campaign is refused once a pre-order has been allocated")]
    public async Task Cancel_AllocatedOrder_Locked()
    {
        var id = await ClosedAsync();
        await PreOrderAsync(id, Api.CustomerId, 2, status: "ReadyToShip");

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/cancel", new { reason = CancelReason, version = (string?)null });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "CAMPAIGN_LOCKED");
        var (campaign, orders, refunds) = await ReadAsync(id);
        Assert.Equal(("Closed", "ReadyToShip"), (campaign.Status, Assert.Single(orders).OrderStatus));
        Assert.Empty(refunds);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #17] Release stock is refused while a paid pre-order still waits for harvest")]
    public async Task ReleaseStock_Waiting_Refused()
    {
        var id = await ClosedAsync();
        await PreOrderAsync(id, Api.CustomerId, 2);

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/release-stock", new { version = (string?)null });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "PREORDERS_WAITING");
        Assert.Null((await ReadAsync(id)).Campaign.StockReleasedAt);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #18] Release stock moves the held quantity back to ordinary stock")]
    public async Task ReleaseStock_NoWaiting_Released()
    {
        var id = await ClosedAsync();
        long batchId;
        await using (var db = Api.Open())
        {
            var batch = new HarvestBatch
            {
                ProductId = ProductId, CropSeasonId = SeasonId, BatchCode = "BATCH-SR-001", ActualHarvestDate = D(10, 25),
                HarvestYield = 30, AvailableQuantity = 0, PreOrderHeldQuantity = 30, PreOrderCampaignId = id,
                ExpirationDate = D(11, 20), Status = "Available", StockEnteredAt = Now.AddDays(-2)
            };
            db.HarvestBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.HarvestBatchId;
        }

        await ApiAssert.Status(await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/release-stock", new { version = (string?)null }),
            HttpStatusCode.OK);

        Assert.Equal(Now, (await ReadAsync(id)).Campaign.StockReleasedAt);
        await using var check = Api.Open();
        var released = await check.HarvestBatches.AsNoTracking().SingleAsync(x => x.HarvestBatchId == batchId);
        Assert.Equal((30m, 0m), (released.AvailableQuantity, released.PreOrderHeldQuantity));
    }

    private object NewCampaign(decimal price, DateOnly cutOff) => new
    {
        campaignName = "Đặt trước sầu riêng vụ mới", productId = ProductId, cropSeasonId = SeasonId, preOrderPrice = price,
        targetQuantity = 50m, maxPerCustomer = 5m, startDate = D(10, 27), cutOffDate = cutOff,
        deliveryFrom = D(11, 20), deliveryTo = D(11, 22), open = false, version = (string?)null
    };

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #19] A pre-order price above the retail price is refused with MSG212")]
    public async Task Create_PriceAboveRetail_Msg212()
    {
        var response = await Api.FarmerA().PostAsJsonAsync(Base, NewCampaign(120_000m, D(11, 10)));

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "MSG212");
        ApiAssert.HasFieldError(problem, "preOrderPrice");
        await using var db = Api.Open();
        Assert.False(await db.PreOrderCampaigns.AnyAsync(x => x.ProductId == ProductId));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #20] A cut-off date after the estimated harvest is refused with MSG199")]
    public async Task Create_CutOffAfterHarvest_Msg199()
    {
        var response = await Api.FarmerA().PostAsJsonAsync(Base, NewCampaign(80_000m, D(11, 25)));

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "VALIDATION");
        ApiAssert.HasFieldError(problem, "cutOffDate");
        Assert.Contains("MSG199", problem.GetProperty("errors").GetProperty("cutOffDate")[0].GetString());
        await using var db = Api.Open();
        Assert.False(await db.PreOrderCampaigns.AnyAsync(x => x.ProductId == ProductId));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #21] A late-delivery proposal before the delivery window has passed is refused")]
    public async Task Propose_NotLate_Refused()
    {
        var id = await ClosedAsync();
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2);

        var response = await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/orders/{orderId}/propose",
            new { deliveryDate = D(11, 24), note = (string?)null, version = (string?)null });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "NOT_LATE");
        var (_, orders, _) = await ReadAsync(id);
        Assert.Null(Reservation(Assert.Single(orders)).ProposalDecision);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FAR-05 #22] A late-delivery proposal on a late pre-order is stored as Pending and the customer is notified")]
    public async Task Propose_Late_Pending()
    {
        // Delivery window 24/10–25/10 has passed on 27/10; the hard deadline is 28/10.
        var id = await ClosedAsync(D(10, 24), D(10, 25));
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-20));

        await ApiAssert.Status(await Api.FarmerA().PostAsJsonAsync($"{Base}/{id}/orders/{orderId}/propose",
            new { deliveryDate = D(10, 28), note = "Lứa sau chín ngày 28/10", version = (string?)null }), HttpStatusCode.OK);

        var (campaign, orders, _) = await ReadAsync(id);
        var reservation = Reservation(Assert.Single(orders));
        Assert.Equal(("Pending", D(10, 28), Now, 0m),
            (reservation.ProposalDecision, reservation.ProposedDeliveryDate!.Value, reservation.ProposedAt!.Value, reservation.ProposedQuantity!.Value));
        Assert.Equal("Fulfilling", campaign.Status);
        await using var db = Api.Open();
        Assert.True(await db.Notifications.AnyAsync(x => x.UserId == Api.CustomerId
            && x.PayloadJson == $"preorder-proposal:{orderId}:InApp"));
    }
}

/// <summary>UC-RC-09 Place and Manage Pre-Order: campaign view, quote checks, my pre-orders, cancel and the reply to a
/// late delivery through the retail API against SQL Server.</summary>
[Trait("Layer", "SqlIntegration"), Trait("UseCase", "UC-RC-09")]
public sealed class RetailPreOrderApiTests : PreOrderApiTestBase
{
    private Task<long> ActiveAsync(decimal committed = 0, decimal? max = 10) =>
        CampaignAsync("Active", D(10, 20), D(11, 10), D(11, 20), D(11, 22), committed: committed, max: max);

    /// <summary>Delivery window 24/10–25/10 has passed on 27/10, so its waiting pre-orders are late.</summary>
    private Task<long> LateAsync() => CampaignAsync("Closed", D(10, 1), D(10, 15), D(10, 24), D(10, 25), committed: 2);

    private static object Quote(long campaignId, decimal quantity) => new
    {
        campaignId, quantity, deliveryMethod = "Standard", notes = (string?)null,
        address = new
        {
            recipientName = "Khách hàng", phone = "0912000001", provinceCode = "100000", province = "Hà Nội",
            districtCode = "100300", district = "Quận Hai Bà Trưng", wardCode = "19", ward = "Phường Quỳnh Lôi",
            detail = "12 Ngõ 5", catalogVersion = ""
        }
    };

    private async Task AssertNoQuoteAsync()
    {
        await using var db = Api.Open();
        Assert.False(await db.RetailCheckoutQuotes.AnyAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #06] The product page shows the Active campaign with the MSG205 badge")]
    public async Task ProductCampaign_Active_Badge()
    {
        var id = await ActiveAsync(committed: 4);

        var json = await ApiAssert.Status(await Api.Anonymous().GetAsync($"api/preorders/products/{ProductId}/campaign"),
            HttpStatusCode.OK);

        Assert.Equal((id, "Active", true, false), (json.GetProperty("campaignId").GetInt64(), json.GetProperty("status").GetString(),
            json.GetProperty("canPreOrder").GetBoolean(), json.GetProperty("productInStock").GetBoolean()));
        Assert.Equal(96m, json.GetProperty("remainingQuantity").GetDecimal());
        Assert.StartsWith("MSG205", json.GetProperty("badge").GetString());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #07] A quote on a Closed campaign is refused with MSG207 and no quote is stored")]
    public async Task Quote_Closed_Msg207()
    {
        var id = await CampaignAsync("Closed", D(10, 1), D(10, 25), D(11, 20), D(11, 22));

        var response = await Api.Customer().PostAsJsonAsync("api/preorders/quotes", Quote(id, 1));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "MSG207");
        await AssertNoQuoteAsync();
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #08] A quote above the per-customer maximum left is refused with MSG206")]
    public async Task Quote_OverMaxPerCustomer_Msg206()
    {
        var id = await ActiveAsync(committed: 3, max: 5);
        await PreOrderAsync(id, Api.CustomerId, 3);

        var response = await Api.Customer().PostAsJsonAsync("api/preorders/quotes", Quote(id, 3));

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "MSG206");
        ApiAssert.HasFieldError(problem, "Quantity");
        Assert.Contains("tối đa 2 kg", problem.GetProperty("errors").GetProperty("Quantity")[0].GetString());
        await AssertNoQuoteAsync();
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #09] A fractional quantity is refused by validation")]
    public async Task Quote_FractionalQuantity_Validation()
    {
        var id = await ActiveAsync();

        var response = await Api.Customer().PostAsJsonAsync("api/preorders/quotes", Quote(id, 1.5m));

        var problem = await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "VALIDATION");
        ApiAssert.HasFieldError(problem, "Quantity");
        await AssertNoQuoteAsync();
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #10] A pre-order quote is refused while the product has ordinary stock")]
    public async Task Quote_ProductInStock_Refused()
    {
        long avocadoSeason;
        await using (var db = Api.Open())
        {
            avocadoSeason = await db.CropSeasons.Where(x => x.ProductId == Api.AvocadoId).Select(x => x.CropSeasonId).SingleAsync();
        }
        var id = await CampaignAsync("Active", D(10, 20), D(11, 10), D(11, 20), D(11, 22),
            productId: Api.AvocadoId, seasonId: avocadoSeason);

        var response = await Api.Customer().PostAsJsonAsync("api/preorders/quotes", Quote(id, 1));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "PRODUCT_IN_STOCK");
        await AssertNoQuoteAsync();
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #11] My pre-orders lists only the customer's own pre-orders with the 100% cancel offer")]
    public async Task Mine_OwnOrdersOnly()
    {
        var id = await ActiveAsync(committed: 3);
        var mine = await PreOrderAsync(id, Api.CustomerId, 2);
        await PreOrderAsync(id, Api.Customer2Id, 1);

        var json = await ApiAssert.Status(await Api.Customer().GetAsync("api/preorders/mine"), HttpStatusCode.OK);

        var row = Assert.Single(json.EnumerateArray());
        Assert.Equal((mine, "AwaitingHarvest", true, 100), (row.GetProperty("orderId").GetInt64(),
            row.GetProperty("orderStatus").GetString(), row.GetProperty("canCancel").GetBoolean(),
            row.GetProperty("refundPercent").GetInt32()));
        Assert.Equal(180_000m, row.GetProperty("refundAmount").GetDecimal());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #12] Cancel with a refund amount that no longer matches is refused (REFUND_CHANGED)")]
    public async Task Cancel_StaleExpectedRefund_Refused()
    {
        var id = await ActiveAsync(committed: 2);
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2);

        var response = await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/cancel",
            new { confirmed = true, expectedRefund = 164_000m });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "REFUND_CHANGED");
        var (campaign, orders, refunds) = await ReadAsync(id);
        Assert.Equal(("AwaitingHarvest", 2m), (Assert.Single(orders).OrderStatus, campaign.CommittedYield));
        Assert.Empty(refunds);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #13] Cancel after the cut-off of a rescheduled campaign refunds 100% (BR-PRE-05)")]
    public async Task Cancel_AfterCutOffRescheduled_FullRefund()
    {
        var id = await CampaignAsync("Closed", D(10, 1), D(10, 20), D(11, 20), D(11, 22), committed: 2,
            rescheduledAt: Now.AddDays(-1));
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-10));

        var json = await ApiAssert.Status(await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/cancel",
            new { confirmed = true, expectedRefund = 180_000m }), HttpStatusCode.OK);

        Assert.Equal((100, 180_000m, 0m), (json.GetProperty("refundPercent").GetInt32(),
            json.GetProperty("refundAmount").GetDecimal(), json.GetProperty("compensation").GetDecimal()));
        Assert.StartsWith("MSG210", json.GetProperty("message").GetString());
        var (campaign, orders, refunds) = await ReadAsync(id);
        var order = Assert.Single(orders);
        Assert.Equal(("Cancelled", "Cancelled", 0m), (order.OrderStatus, Reservation(order).ReservationStatus, campaign.CommittedYield));
        Assert.Equal(180_000m, Assert.Single(refunds).Amount);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #14] Cancel without confirmation is refused and the order is kept")]
    public async Task Cancel_NotConfirmed_Validation()
    {
        var id = await ActiveAsync(committed: 2);
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2);

        var response = await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/cancel",
            new { confirmed = false, expectedRefund = (decimal?)null });

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "VALIDATION");
        Assert.Equal("AwaitingHarvest", Assert.Single((await ReadAsync(id)).Orders).OrderStatus);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #15] Another customer's pre-order cannot be cancelled (not found)")]
    public async Task Cancel_OtherCustomer_NotFound()
    {
        var id = await ActiveAsync(committed: 2);
        var orderId = await PreOrderAsync(id, Api.Customer2Id, 2);

        var response = await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/cancel",
            new { confirmed = true, expectedRefund = (decimal?)null });

        await ApiAssert.Problem(response, HttpStatusCode.NotFound, "NOT_FOUND");
        var (_, orders, refunds) = await ReadAsync(id);
        Assert.Equal("AwaitingHarvest", Assert.Single(orders).OrderStatus);
        Assert.Empty(refunds);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #16] Choosing Wait on a pending late-delivery proposal is stored and the Farmer is notified")]
    public async Task Proposal_Wait_Stored()
    {
        var id = await LateAsync();
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-20), proposal: "Pending",
            proposedAt: Now.AddHours(-2), proposedDate: D(10, 28));

        await ApiAssert.Status(await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/proposal", new { choice = "Wait" }),
            HttpStatusCode.OK);

        var (_, orders, refunds) = await ReadAsync(id);
        var order = Assert.Single(orders);
        Assert.Equal(("AwaitingHarvest", "Wait", Now), (order.OrderStatus, Reservation(order).ProposalDecision,
            Reservation(order).ProposalDecidedAt!.Value));
        Assert.Empty(refunds);
        await using var db = Api.Open();
        Assert.True(await db.Notifications.AnyAsync(x => x.UserId == Api.FarmerAId
            && x.PayloadJson == $"preorder-proposal-farmer:{orderId}"));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #17] Choosing Wait after the 24-hour reply window is refused (PROPOSAL_CLOSED)")]
    public async Task Proposal_WaitExpired_Refused()
    {
        var id = await LateAsync();
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-20), proposal: "Pending",
            proposedAt: Now.AddHours(-25), proposedDate: D(10, 28));

        var response = await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/proposal", new { choice = "Wait" });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "PROPOSAL_CLOSED");
        Assert.Equal("Pending", Reservation(Assert.Single((await ReadAsync(id)).Orders)).ProposalDecision);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #18] Cancelling a late pre-order refunds 100% including the delivery fee")]
    public async Task Proposal_CancelLate_FullRefund()
    {
        var id = await LateAsync();
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-20));

        var json = await ApiAssert.Status(await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/proposal",
            new { choice = "Cancel" }), HttpStatusCode.OK);

        Assert.Equal((100, 180_000m), (json.GetProperty("refundPercent").GetInt32(), json.GetProperty("refundAmount").GetDecimal()));
        var (campaign, orders, refunds) = await ReadAsync(id);
        var order = Assert.Single(orders);
        Assert.Equal(("Cancelled", "Cancel", 0m), (order.OrderStatus, Reservation(order).ProposalDecision, campaign.CommittedYield));
        var refund = Assert.Single(refunds);
        Assert.Equal((180_000m, RefundTransaction.StatusPending), (refund.Amount, refund.RefundStatus));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-RC-09 #19] Taking the part kept is refused when nothing has been kept (PROPOSAL_CLOSED)")]
    public async Task Proposal_PartialNothingKept_Refused()
    {
        var id = await LateAsync();
        var orderId = await PreOrderAsync(id, Api.CustomerId, 2, placedAt: Now.AddDays(-20));

        var response = await Api.Customer().PostAsJsonAsync($"api/preorders/{orderId}/proposal", new { choice = "Partial" });

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "PROPOSAL_CLOSED");
        var (_, orders, refunds) = await ReadAsync(id);
        Assert.Equal("AwaitingHarvest", Assert.Single(orders).OrderStatus);
        Assert.Empty(refunds);
    }
}
