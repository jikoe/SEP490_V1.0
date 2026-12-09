using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.UnitTests.PreOrders;

/// <summary>In-memory doubles and sample data for UC-FAR-05 / UC-RC-09 tests.</summary>
internal sealed class PreOrderWorld
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 4, 3, 0, 0, TimeSpan.Zero); // 10:00 in Vietnam
    public static readonly DateOnly Today = new(2026, 12, 4);
    public const long BuyerId = 2;
    public const long FarmerUserId = 3;

    public PreOrderClock Clock { get; } = new(T0);
    public PreOrderStore Store { get; } = new();
    public PreOrderUnitOfWork UnitOfWork { get; } = new();
    public PreOrderShipping Shipping { get; } = new();
    public PreOrderCatalog Catalog { get; } = new();
    public CheckoutPolicy Policy { get; } = new();
    public Product Mango { get; }
    public CropSeason Season { get; }
    public PreOrderCampaign Campaign { get; }

    public PreOrderWorld()
    {
        var buyer = new User { UserId = BuyerId, Role = "RetailCustomer", Status = "Active", FullName = "Khách A" };
        var farmerUser = new User { UserId = FarmerUserId, Role = "Farmer", Status = "Active", FullName = "Nông dân B" };
        Store.Users[BuyerId] = buyer;
        Store.Users[FarmerUserId] = farmerUser;
        var farm = new FarmerProfile
        {
            FarmerProfileId = 7, UserId = FarmerUserId, User = farmerUser, FarmName = "Nông trại B",
            VerificationStatus = "Approved", PickupProvinceCode = "79", PickupDistrictCode = "760"
        };
        Store.Farms.Add(farm);
        Mango = new Product
        {
            ProductId = 20, ProductName = "Xoài cát", Unit = "kg", BaseRetailPrice = 60_000m, CategoryId = 1,
            ApprovalStatus = "Approved", IsPublished = true, FarmerProfileId = 7, FarmerProfile = farm,
            Category = new Category { CategoryId = 1, CategoryName = "Trái cây", IsActive = true }
        };
        Mango.ProductImages.Add(new ProductImage { ImageUrl = "https://example.test/xoai.png", IsPrimary = true });
        Store.Products.Add(Mango);
        Season = new CropSeason
        {
            CropSeasonId = 40, FarmerProfileId = 7, ProductId = 20, Product = Mango, SeasonName = "Vụ xoài 2027",
            CropVariety = "Cát Hòa Lộc", Status = "Growing", EstimatedHarvestDate = new DateOnly(2027, 1, 20),
            EstimatedYield = 1000m, YieldUnit = "kg"
        };
        Store.Seasons.Add(Season);
        Store.Offtake.Add(new ContractLine
        {
            CropSeasonId = 40, CommittedQuantity = 300m, UnitSnapshot = "kg",
            B2bcontract = new B2bcontract { Status = "Active" }
        });
        Campaign = new PreOrderCampaign
        {
            PreOrderCampaignId = 100, ProductId = 20, Product = Mango, CropSeasonId = 40, CropSeason = Season,
            CampaignName = "Xoài Tết", Status = PreOrderRules.Active, PreOrderPrice = 50_000m, TargetYield = 500m,
            CommittedYield = 0, DepositPercentage = 100, MaxPerCustomer = 10m,
            StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
            DeliveryFrom = new DateOnly(2027, 1, 25), DeliveryTo = new DateOnly(2027, 1, 27),
            CreatedAt = T0.UtcDateTime.AddDays(-5), UpdatedAt = T0.UtcDateTime.AddDays(-5)
        };
        Store.AddCampaign(Campaign);
    }

    public RetailPreOrderService Customer(long actorId = BuyerId) => new(Store, UnitOfWork, new PreOrderActor(actorId),
        Clock, Policy, Catalog, Shipping);

    public FarmerPreOrderCampaignService Farmer(long actorId = FarmerUserId) =>
        new(Store, UnitOfWork, new PreOrderActor(actorId), Clock);

    public static CheckoutAddress Address() => new("Khách A", "0901234567", "79", "TP HCM", "760", "Quận 1", "26734",
        "Bến Nghé", "1 Lê Lợi");

    public static PreOrderQuoteRequest QuoteRequest(decimal quantity = 4m, long campaignId = 100) =>
        new(campaignId, quantity, Address(), "Standard", null);

    /// <summary>Quotes and places a pre-order, then confirms the SePay payment like BankTransferReconciler.</summary>
    public async Task<Order> PaidPreOrderAsync(decimal quantity = 4m)
    {
        var quote = await Customer().QuoteAsync(QuoteRequest(quantity), default);
        if (!quote.IsSuccess) throw new InvalidOperationException(quote.Error!.Message);
        var placed = await Customer().PlaceAsync(new PlaceOrderRequest(quote.Value!.Id, Guid.NewGuid().ToString("D"), true),
            default);
        if (!placed.IsSuccess) throw new InvalidOperationException(placed.Error!.Message);
        var order = Store.Orders.Single(x => x.OrderId == placed.Value!.Id);
        var payment = order.PaymentTransactions.Single();
        payment.PaymentTransactionId = 500 + order.OrderId;
        payment.PaymentStatus = "Success";
        payment.PaidAt = Clock.GetUtcNow().UtcDateTime;
        var reservation = order.SellerOrders.Single().OrderItems.Single().PreOrderReservation!;
        reservation.ReservationStatus = PreOrderRules.Confirmed;
        reservation.PreOrderCampaign.CommittedYield += reservation.Quantity;
        order.OrderStatus = PreOrderRules.AwaitingHarvest;
        order.SellerOrders.Single().Status = PreOrderRules.AwaitingHarvest;
        return order;
    }
}

internal sealed class PreOrderClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class PreOrderActor(long userId) : IActorContext
{
    public long UserId { get; } = userId;
}

internal sealed class PreOrderUnitOfWork : IUseCaseUnitOfWork
{
    public int Saves { get; private set; }
    public int Commits { get; private set; }

    public Task<ITransaction> BeginAsync(CancellationToken cancellationToken) =>
        Task.FromResult<ITransaction>(new Transaction(this));

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        return Task.CompletedTask;
    }

    private sealed class Transaction(PreOrderUnitOfWork owner) : ITransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            owner.Commits++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class PreOrderShipping : IShippingRateProvider
{
    public decimal Fee { get; set; } = 30_000m;
    public bool Unsupported { get; set; }
    public int Calls { get; private set; }

    public int EstimatedDeliveryDays(string deliveryMethod) => 2;

    public Task<ShippingRateResult?> GetRateAsync(ShippingRateRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<ShippingRateResult?>(new ShippingRateResult(!Unsupported, Unsupported ? null : Fee));
    }
}

internal sealed class PreOrderCatalog : IAddressCatalog
{
    public Task<IReadOnlyList<ProvinceOption>> GetProvincesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProvinceOption>>([]);
    public Task<IReadOnlyList<DistrictOption>> GetDistrictsAsync(string provinceCode, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DistrictOption>>([]);
    public Task<IReadOnlyList<WardOption>> GetWardsAsync(string districtCode, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WardOption>>([]);
    public Task<CheckoutAddress?> NormalizeAsync(CheckoutAddress address, CancellationToken ct) =>
        Task.FromResult<CheckoutAddress?>(address with { CatalogVersion = "test" });
}

internal sealed class PreOrderStore : IPreOrderRepository
{
    public Dictionary<long, User> Users { get; } = [];
    public List<FarmerProfile> Farms { get; } = [];
    public List<Product> Products { get; } = [];
    public List<CropSeason> Seasons { get; } = [];
    public List<ContractLine> Offtake { get; } = [];
    public List<PreOrderCampaign> Campaigns { get; } = [];
    public List<Order> Orders { get; } = [];
    public List<RetailCheckoutQuote> Quotes { get; } = [];
    public List<Notification> Notifications { get; } = [];
    public List<AuditLog> Audits { get; } = [];
    public List<HarvestBatch> Batches { get; } = [];
    public List<InventoryMovement> Movements { get; } = [];
    public decimal Stock { get; set; }
    public UserBankAccount? Account { get; set; }

    public Task<User?> UserAsync(long userId, CancellationToken cancellationToken) =>
        Task.FromResult(Users.GetValueOrDefault(userId));

    public Task<FarmerProfile?> FarmerByUserAsync(long userId, CancellationToken cancellationToken) =>
        Task.FromResult(Farms.FirstOrDefault(x => x.UserId == userId));

    public Task<IReadOnlyList<Product>> FarmerProductsAsync(long farmerProfileId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Product>>(Products
            .Where(x => x.FarmerProfileId == farmerProfileId && x.ApprovalStatus == "Approved").ToList());

    public Task<IReadOnlyList<CropSeason>> FarmerSeasonsAsync(long farmerProfileId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CropSeason>>(Seasons.Where(x => x.FarmerProfileId == farmerProfileId).ToList());

    public Task<IReadOnlyList<ContractLine>> OfftakeCommitmentsAsync(long cropSeasonId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ContractLine>>(Offtake.Where(x => x.CropSeasonId == cropSeasonId).ToList());

    public Task<IReadOnlyList<PreOrderCampaign>> SeasonCampaignsAsync(long cropSeasonId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreOrderCampaign>>(Campaigns.Where(x => x.CropSeasonId == cropSeasonId).ToList());

    public Task<(IReadOnlyList<PreOrderCampaign> Items, int Total)> SearchCampaignsAsync(long farmerProfileId,
        PreOrderCampaignQuery query, CancellationToken cancellationToken)
    {
        var statuses = PreOrderRules.FilterStatuses(query.Status) ?? [];
        var rows = Campaigns.Where(x => x.Product.FarmerProfileId == farmerProfileId
            && (statuses.Length == 0 || statuses.Contains(x.Status))).ToList();
        return Task.FromResult<(IReadOnlyList<PreOrderCampaign>, int)>((rows, rows.Count));
    }

    public Task<PreOrderCampaign?> FarmerCampaignAsync(long farmerProfileId, long campaignId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Campaigns.FirstOrDefault(x => x.PreOrderCampaignId == campaignId
            && x.Product.FarmerProfileId == farmerProfileId));

    public Task<bool> ProductHasOpenCampaignAsync(long productId, long? exceptCampaignId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Campaigns.Any(x => x.ProductId == productId && x.PreOrderCampaignId != (exceptCampaignId ?? 0)
            && x.Status is PreOrderRules.Upcoming or PreOrderRules.Active));

    public Task<IReadOnlyList<Order>> CampaignOrdersAsync(long campaignId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>(Orders.Where(x => x.SellerOrders
            .Any(s => s.OrderItems.Any(i => i.PreOrderCampaignId == campaignId))).ToList());

    public Task<IReadOnlyList<Order>> FarmerPreOrdersAsync(long farmerProfileId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>(Orders.Where(x => x.IsPreOrder
            && x.SellerOrders.Any(s => s.FarmerProfileId == farmerProfileId)).OrderByDescending(x => x.OrderId).ToList());

    public Task<IReadOnlyDictionary<long, int>> PaidPreOrderCountsAsync(IReadOnlyCollection<long> campaignIds,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<long, int>>(new Dictionary<long, int>());

    public Task<UserBankAccount?> RefundAccountAsync(long userId, CancellationToken cancellationToken) =>
        Task.FromResult(Account);

    public Task<PreOrderCampaign?> CampaignForSaleAsync(long campaignId, CancellationToken cancellationToken) =>
        Task.FromResult(Campaigns.FirstOrDefault(x => x.PreOrderCampaignId == campaignId));

    public Task<PreOrderCampaign?> LatestCampaignForProductAsync(long productId, CancellationToken cancellationToken) =>
        Task.FromResult(Campaigns.Where(x => x.ProductId == productId
                && x.Status is PreOrderRules.Upcoming or PreOrderRules.Active or PreOrderRules.Closed)
            .OrderByDescending(x => x.PreOrderCampaignId).FirstOrDefault());

    public Task<decimal> AvailableStockAsync(long productId, DateOnly today, CancellationToken cancellationToken) =>
        Task.FromResult(Stock);

    public Task<bool> IsCategoryArchivedAsync(long categoryId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<decimal> CustomerOpenQuantityAsync(long buyerUserId, long campaignId, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult(Orders.Where(x => x.BuyerUserId == buyerUserId)
            .SelectMany(x => x.SellerOrders).SelectMany(x => x.OrderItems)
            .Select(x => x.PreOrderReservation).Where(x => x is not null && x.PreOrderCampaignId == campaignId
                && (x.ReservationStatus == PreOrderRules.Confirmed
                    || x.ReservationStatus == PreOrderRules.Reserved && x.ExpiresAt > nowUtc))
            .Sum(x => x!.Quantity));

    public Task<Order?> ExistingOrderAsync(long buyerUserId, string requestKey, Guid quoteId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Orders.FirstOrDefault(x => x.BuyerUserId == buyerUserId && x.CheckoutRequestKey == requestKey)
            ?? Orders.FirstOrDefault(x => x.BuyerUserId == buyerUserId && x.RetailQuoteId == quoteId));

    public Task<RetailCheckoutQuote?> QuoteAsync(Guid quoteId, long buyerUserId, CancellationToken cancellationToken) =>
        Task.FromResult(Quotes.FirstOrDefault(x => x.QuoteId == quoteId && x.BuyerUserId == buyerUserId));

    public Task<IReadOnlyList<Order>> BuyerPreOrdersAsync(long buyerUserId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>(Orders.Where(x => x.BuyerUserId == buyerUserId && x.IsPreOrder).ToList());

    public Task<Order?> BuyerPreOrderAsync(long buyerUserId, long orderId, CancellationToken cancellationToken) =>
        Task.FromResult(Orders.FirstOrDefault(x => x.OrderId == orderId && x.BuyerUserId == buyerUserId
            && x.IsPreOrder));

    public Task<IReadOnlyList<PreOrderCampaign>> OpenCampaignsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PreOrderCampaign>>(Campaigns
            .Where(x => x.Status is PreOrderRules.Upcoming or PreOrderRules.Active).ToList());

    public Task<PreOrderCampaign?> StockHoldCampaignAsync(long productId, long cropSeasonId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Campaigns.Where(x => x.ProductId == productId && x.CropSeasonId == cropSeasonId
            && PreOrderRules.HoldsStock(x)).OrderByDescending(x => x.PreOrderCampaignId).FirstOrDefault());

    public Task<IReadOnlyList<Order>> DueTodayPreOrdersAsync(DateOnly today, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>(Orders.Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest
            && x.SellerOrders.SelectMany(s => s.OrderItems)
                .Any(i => i.PreOrderReservation?.PreOrderCampaign.DeliveryTo == today)).ToList());

    public Task<IReadOnlyList<HarvestBatch>> HeldBatchesAsync(long campaignId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HarvestBatch>>(Batches
            .Where(x => x.PreOrderCampaignId == campaignId && x.PreOrderHeldQuantity > 0).ToList());

    public Task<IReadOnlyList<HarvestBatch>> SeasonBatchesAsync(long productId, long cropSeasonId, DateOnly today,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HarvestBatch>>(Batches.Where(x => x.ProductId == productId
                && x.CropSeasonId == cropSeasonId && x.IsReservableForCheckout(today)
                && (x.AvailableQuantity > 0 || x.PreOrderHeldQuantity > 0))
            .OrderBy(x => x.ActualHarvestDate).ThenBy(x => x.HarvestBatchId).ToList());

    public Task<IReadOnlyList<Order>> LatePreOrdersAsync(DateOnly today, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Order>>(Orders.Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest
            && x.SellerOrders.SelectMany(s => s.OrderItems).Any(i => i.PreOrderReservation?.PreOrderCampaign.DeliveryTo < today))
            .ToList());

    public Task<IReadOnlySet<string>> SentNoticeKeysAsync(IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(Notifications.Where(x => x.PayloadJson != null && keys.Contains(x.PayloadJson))
            .Select(x => x.PayloadJson!).ToHashSet());

    public Task<IReadOnlyList<(PreOrderCampaign Campaign, IReadOnlyList<string> OrderStatuses)>> FulfillingCampaignsAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<(PreOrderCampaign Campaign, IReadOnlyList<string> OrderStatuses)>>(Campaigns
            .Where(x => x.Status == PreOrderRules.Fulfilling)
            .Select(c => (c, (IReadOnlyList<string>)Orders.SelectMany(o => o.SellerOrders)
                .Where(s => s.OrderItems.Any(i => i.PreOrderCampaignId == c.PreOrderCampaignId))
                .Select(s => s.Status).ToList()))
            .ToList());

    public void AddMovement(InventoryMovement movement) => Movements.Add(movement);

    public void AddCampaign(PreOrderCampaign campaign)
    {
        if (campaign.PreOrderCampaignId == 0)
        {
            campaign.PreOrderCampaignId = 100 + Campaigns.Count;
        }
        campaign.Product ??= Products.Single(x => x.ProductId == campaign.ProductId);
        campaign.CropSeason ??= Seasons.Single(x => x.CropSeasonId == campaign.CropSeasonId);
        Campaigns.Add(campaign);
    }

    public void AddQuote(RetailCheckoutQuote quote) => Quotes.Add(quote);

    /// <summary>Gives ids and links the reservation to its campaign, as EF would on save.</summary>
    public void AddOrder(Order order)
    {
        order.OrderId = 1 + Orders.Count;
        order.BuyerUser = Users[order.BuyerUserId];
        foreach (var seller in order.SellerOrders)
        {
            seller.SellerOrderId = 10 * order.OrderId + 1;
            seller.Order = order;
            foreach (var item in seller.OrderItems)
            {
                item.OrderItemId = 100 * order.OrderId + 1;
                item.SellerOrder = seller;
                if (item.PreOrderReservation is { } reservation)
                {
                    reservation.OrderItem = item;
                    reservation.OrderItemId = item.OrderItemId;
                    reservation.PreOrderCampaignId = reservation.PreOrderCampaign.PreOrderCampaignId;
                    reservation.PreOrderCampaign.PreOrderReservations.Add(reservation);
                }
            }
        }
        Orders.Add(order);
    }

    public void AddNotification(Notification notification) => Notifications.Add(notification);

    public void AddAudit(AuditLog audit) => Audits.Add(audit);
}
