using AgriSustain.Application.DTOs.B2B;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.B2B;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.B2B;

[Trait("UseCase", "UC-WB-03")]
public sealed class WholesaleOrderServiceTests
{
    [Theory]
    [InlineData(null, "AwaitingInvoice")]
    [InlineData("Issued", "PendingPayment")]
    [InlineData("PartiallyPaid", "PartiallyPaid")]
    [InlineData("Paid", "Paid")]
    public async Task ShippingContractOrderUsesMilestoneInvoiceStatus(string? invoiceStatus, string expected)
    {
        var repository = new FakeWholesaleOrderRepository();
        var milestone = new ContractMilestone { ContractMilestoneId = 12 };
        if (invoiceStatus is not null)
            milestone.Invoices.Add(new Invoice { InvoiceStatus = invoiceStatus });

        var sellerOrder = new SellerOrder { B2bcontractId = 7, Status = "Shipping" };
        sellerOrder.Shipments.Add(new Shipment { ContractMilestone = milestone });
        var order = new Order { OrderCode = "CT-demo", OrderStatus = "Shipping", PaymentMethod = "Contract" };
        order.SellerOrders.Add(sellerOrder);
        repository.Orders.Add(order);

        var service = new WholesaleOrderService(repository);
        var result = await service.GetWholesaleOrderDetailByCodeAsync(order.OrderCode, default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Shipping", result.Data!.OrderStatus);
        Assert.Equal(expected, result.Data.PaymentStatus);
        Assert.Equal(7L, result.Data.ContractId);
        Assert.Empty(order.PaymentTransactions);
    }

    [Fact]
    public async Task ShippingWholesaleOrderWithoutPaymentIsUnpaid()
    {
        var repository = new FakeWholesaleOrderRepository();
        var order = new Order { OrderCode = "WS-demo", OrderStatus = "Shipping" };
        repository.Orders.Add(order);
        var service = new WholesaleOrderService(repository);

        var result = await service.GetWholesaleOrderDetailByCodeAsync(order.OrderCode, default);

        Assert.True(result.IsSuccess);
        Assert.Equal("PendingPayment", result.Data!.PaymentStatus);
    }

    [Fact]
    public async Task ConfirmSePayWholesaleOrderAsync_UnverifiedSePay_CannotMarkOrderPaid()
    {
        var repo = new FakeWholesaleOrderRepository();
        var order = new Order { OrderId = 1, OrderType = "Wholesale", OrderCode = "WS-TEST", OrderStatus = "Pending" };
        repo.Orders.Add(order);

        var result = await new WholesaleOrderService(repo).ConfirmSePayWholesaleOrderAsync(order.OrderCode, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(409, result.StatusCode);
        Assert.Empty(order.PaymentTransactions);
        Assert.Empty(repo.Notifications);
    }

    private sealed class FakeWholesaleOrderRepository : IWholesaleOrderRepository
    {
        public readonly Dictionary<long, Product> Products = new();
        public readonly Dictionary<long, WholesaleBuyerProfile> BuyerProfiles = new();
        public readonly Dictionary<long, User> Users = new();
        public readonly Dictionary<long, List<HarvestBatch>> ProductBatches = new();
        public readonly Dictionary<string, Voucher> Vouchers = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<long, int> ReservedVoucherCounts = new();
        public readonly Dictionary<long, Dictionary<long, int>> CustomerVoucherUses = new();
        public readonly List<Order> Orders = new();
        public readonly List<Notification> Notifications = new();

        public int CreateOrderCalls { get; private set; }
        public int SaveChangesCalls { get; private set; }

        public Task<Product?> GetWholesaleProductAsync(long productId, CancellationToken cancellationToken)
        {
            Products.TryGetValue(productId, out var product);
            return Task.FromResult(product);
        }

        public Task<WholesaleBuyerProfile?> GetBuyerKycProfileAsync(long userId, CancellationToken cancellationToken)
        {
            BuyerProfiles.TryGetValue(userId, out var profile);
            return Task.FromResult(profile);
        }

        public Task<User?> GetUserByIdAsync(long userId, CancellationToken cancellationToken)
        {
            Users.TryGetValue(userId, out var user);
            return Task.FromResult(user);
        }

        public Task<IReadOnlyList<HarvestBatch>> GetAvailableHarvestBatchesAsync(long productId, CancellationToken cancellationToken)
        {
            if (ProductBatches.TryGetValue(productId, out var batches))
            {
                var available = batches.Where(b => b.AvailableQuantity > 0).ToList();
                return Task.FromResult<IReadOnlyList<HarvestBatch>>(available);
            }
            return Task.FromResult<IReadOnlyList<HarvestBatch>>(new List<HarvestBatch>());
        }

        public Task<Order> CreateOrderAsync(Order order, CancellationToken cancellationToken)
        {
            CreateOrderCalls++;
            order.OrderId = Orders.Count + 1;
            Orders.Add(order);
            return Task.FromResult(order);
        }

        public Task AddNotificationAsync(Notification notification, CancellationToken cancellationToken)
        {
            notification.NotificationId = Notifications.Count + 1;
            Notifications.Add(notification);
            return Task.CompletedTask;
        }

        public Task<Order?> GetOrderByCodeAsync(string orderCode, CancellationToken cancellationToken)
        {
            var order = Orders.FirstOrDefault(o => o.OrderCode == orderCode);
            return Task.FromResult(order);
        }

        public Task<IReadOnlyList<Order>> GetBuyerWholesaleOrdersAsync(long buyerUserId, CancellationToken cancellationToken)
        {
            var list = Orders.Where(o => buyerUserId <= 0 || o.BuyerUserId == buyerUserId).ToList();
            return Task.FromResult<IReadOnlyList<Order>>(list);
        }

        public Task<Order?> GetWholesaleOrderForPaymentAsync(string orderCode, CancellationToken cancellationToken)
        {
            var order = Orders.FirstOrDefault(o => o.OrderCode == orderCode);
            return Task.FromResult(order);
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveChangesCalls++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Voucher>> GetActiveVouchersAsync(long farmerProfileId, CancellationToken cancellationToken)
        {
            var list = Vouchers.Values
                .Where(v => v.IsActive && (!v.FarmerProfileId.HasValue || v.FarmerProfileId.Value == farmerProfileId))
                .ToList();
            return Task.FromResult<IReadOnlyList<Voucher>>(list);
        }

        public Task<Voucher?> GetVoucherByCodeAsync(string voucherCode, CancellationToken cancellationToken)
        {
            Vouchers.TryGetValue(voucherCode, out var voucher);
            return Task.FromResult(voucher);
        }

        public Task<int> GetReservedVoucherCountAsync(long voucherId, CancellationToken cancellationToken)
        {
            ReservedVoucherCounts.TryGetValue(voucherId, out var count);
            return Task.FromResult(count);
        }

        public Task<IReadOnlyDictionary<long, int>> GetCustomerVoucherUsesAsync(long buyerUserId, CancellationToken cancellationToken)
        {
            if (CustomerVoucherUses.TryGetValue(buyerUserId, out var uses))
            {
                return Task.FromResult<IReadOnlyDictionary<long, int>>(uses);
            }
            return Task.FromResult<IReadOnlyDictionary<long, int>>(new Dictionary<long, int>());
        }
    }

    private static (FakeWholesaleOrderRepository Repo, Product Product, User Buyer, WholesaleBuyerProfile Kyc) SetupTestData(
        decimal wholesalePrice = 100000m,
        decimal moq = 100m,
        decimal batch1Qty = 500m,
        decimal? batch2Qty = null)
    {
        var repo = new FakeWholesaleOrderRepository();

        var farmerUser = new User { UserId = 10, FullName = "Nguyễn Văn Nông", Email = "farmer@example.com" };
        var farmerProfile = new FarmerProfile
        {
            FarmerProfileId = 1,
            UserId = 10,
            FarmName = "Nông Trại Rau Sạch Đà Lạt",
            RepresentativeName = "Nguyễn Văn Nông",
            Address = "Xuân Thọ, Đà Lạt, Lâm Đồng",
            User = farmerUser,
            FarmCertificates = new List<FarmCertificate>
            {
                new() { CertificateType = "VietGAP", VerificationStatus = "Verified" }
            }
        };

        var product = new Product
        {
            ProductId = 100,
            ProductName = "Cà Chua Beef Xuất Khẩu",
            Unit = "kg",
            BaseRetailPrice = wholesalePrice * 1.4m,
            WholesalePrice = wholesalePrice,
            WholesaleMinQuantity = moq,
            ApprovalStatus = "Approved",
            IsPublished = true,
            FarmerProfileId = 1,
            FarmerProfile = farmerProfile,
            Category = new Category { CategoryId = 1, CategoryName = "Rau củ quả" }
        };
        repo.Products[100] = product;

        var batches = new List<HarvestBatch>
        {
            new()
            {
                HarvestBatchId = 201,
                ProductId = 100,
                BatchCode = "BATCH-CC-01",
                AvailableQuantity = batch1Qty,
                Status = "InStock",
                ActualHarvestDate = new DateOnly(2026, 11, 1),
                StockEnteredAt = new DateTime(2026, 11, 1)
            }
        };
        if (batch2Qty.HasValue)
        {
            batches.Add(new HarvestBatch
            {
                HarvestBatchId = 202,
                ProductId = 100,
                BatchCode = "BATCH-CC-02",
                AvailableQuantity = batch2Qty.Value,
                Status = "InStock",
                ActualHarvestDate = new DateOnly(2026, 11, 3),
                StockEnteredAt = new DateTime(2026, 11, 3)
            });
        }
        repo.ProductBatches[100] = batches;

        var buyerUser = new User
        {
            UserId = 20,
            FullName = "Trần Doanh Nghiệp",
            Email = "buyer@corp.vn",
            PhoneNumber = "0912345678",
            Status = "Active",
            Role = "WholesaleBuyer"
        };
        repo.Users[20] = buyerUser;

        var buyerKyc = new WholesaleBuyerProfile
        {
            WholesaleBuyerProfileId = 5,
            UserId = 20,
            CompanyName = "Công Ty Thực Phẩm Xanh Á Châu",
            TaxCode = "0312345678",
            RepresentativeName = "Trần Doanh Nghiệp",
            BusinessAddress = "Khu Công Nghiệp Tân Bình, TP. Hồ Chí Minh",
            VerificationStatus = "Approved"
        };
        repo.BuyerProfiles[20] = buyerKyc;

        return (repo, product, buyerUser, buyerKyc);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC01] Standard wholesale order applies MOQ wholesale price, reserves batch for 15m, records invoice notes, and notifies both parties")]
    public async Task CreateWholesaleOrderAsync_ValidRequest_CreatesOrderReservesBatchAndNotifiesBothParties()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 100000m, moq: 100m, batch1Qty: 500m);
        var service = new WholesaleOrderService(repo);
        var beforeUtc = DateTime.UtcNow;

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 150m,
            WarehouseAddress: "Kho Tân Bình, TP.HCM",
            ProvinceCode: "79",
            ProvinceName: "TP.HCM",
            DistrictCode: null,
            DistrictName: null,
            WardCode: null,
            WardName: null,
            RecipientName: "Nguyễn Văn A",
            RecipientPhone: "0901234567",
            CompanyName: "Công Ty Thực Phẩm Xanh Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: DateTime.UtcNow.AddDays(2),
            PaymentMethod: "SePay",
            OrderNotes: "Giao buổi sáng",
            RequestKey: "REQ-UTC01");

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.StartsWith("WS-", result.Data!.OrderCode);
        Assert.Equal("PendingConfirmation", result.Data.OrderStatus);
        Assert.Equal(100000m, result.Data.UnitPrice);
        Assert.Equal(15000000m, result.Data.Subtotal);
        Assert.Equal(250000m, result.Data.DeliveryFee); // ceil(150/100) * 125,000
        Assert.Equal(15250000m, result.Data.FinalAmount);
        Assert.NotNull(result.Data.ReservationExpiresAt);
        var expiryDelta = result.Data.ReservationExpiresAt!.Value - beforeUtc;
        Assert.InRange(expiryDelta.TotalMinutes, 14.5, 16.0);

        // Batch reservation
        var batch = repo.ProductBatches[100][0];
        Assert.Equal(350m, batch.AvailableQuantity);
        Assert.Equal(150m, batch.ReservedQuantity);

        // Persisted order & invoice metadata
        Assert.Equal(1, repo.CreateOrderCalls);
        var persistedOrder = Assert.Single(repo.Orders);
        Assert.Equal("Pending", persistedOrder.OrderStatus);
        Assert.Contains("[Hóa đơn DN: Công Ty Thực Phẩm Xanh Á Châu - MST: 0101234561]", persistedOrder.OrderNotes);
        Assert.Contains(persistedOrder.PaymentTransactions, p => p.GatewayProvider == "SePay" && p.PaymentStatus == "Pending");

        // Notifications to Farmer (Email) & Buyer (InApp)
        Assert.Equal(2, repo.Notifications.Count);
        Assert.Contains(repo.Notifications, n => n.UserId == 10 && n.DeliveryChannel == "Email");
        Assert.Contains(repo.Notifications, n => n.UserId == 20 && n.DeliveryChannel == "InApp");
    }

    [Fact(DisplayName = "[UC-WB-03 UTC02] Multi-batch FIFO allocation splits quantity across batches in order using single wholesale price")]
    public async Task CreateWholesaleOrderAsync_MultiBatchFifo_SplitsAllocationInSequence()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 100000m, moq: 100m, batch1Qty: 150m, batch2Qty: 200m);
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 250m,
            WarehouseAddress: "Kho Tân Bình, TP.HCM",
            ProvinceCode: "79", ProvinceName: "TP.HCM",
            DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Nguyễn Văn A",
            RecipientPhone: "0901234567",
            CompanyName: "Công Ty Thực Phẩm Xanh Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: DateTime.UtcNow.AddDays(3),
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: "REQ-UTC02");

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(100000m, result.Data!.UnitPrice);
        Assert.Equal(25000000m, result.Data.Subtotal);
        Assert.Equal(375000m, result.Data.DeliveryFee); // ceil(250/100) * 125,000
        Assert.Equal(25375000m, result.Data.FinalAmount);
        Assert.Equal(2, result.Data.BatchAllocations.Count);
        Assert.Equal(150m, result.Data.BatchAllocations[0].AllocatedQuantity);
        Assert.Equal(100m, result.Data.BatchAllocations[1].AllocatedQuantity);

        var batches = repo.ProductBatches[100];
        Assert.Equal(0m, batches[0].AvailableQuantity);
        Assert.Equal(150m, batches[0].ReservedQuantity);
        Assert.Equal(100m, batches[1].AvailableQuantity);
        Assert.Equal(100m, batches[1].ReservedQuantity);
        Assert.Equal(1, repo.CreateOrderCalls);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC03] Eligible voucher applies capped discount and reserves VoucherRedemption on order creation")]
    public async Task CreateWholesaleOrderAsync_WithEligibleVoucher_AppliesCappedDiscountAndReservesVoucher()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 100000m, moq: 100m, batch1Qty: 1000m);
        repo.Vouchers["B2B10"] = new Voucher
        {
            VoucherId = 77,
            VoucherCode = "B2B10",
            DiscountType = "Percentage",
            DiscountValue = 10m,
            MaxDiscountAmount = 500000m,
            MinOrderAmount = 10000000m,
            IsActive = true,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(10),
            PerCustomerLimit = 3,
            UsageLimit = 50,
            UsedCount = 0,
            FarmerProfileId = 1
        };

        var service = new WholesaleOrderService(repo);
        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 600m,
            WarehouseAddress: "Kho Tổng Bình Dương",
            ProvinceCode: "74", ProvinceName: "Bình Dương",
            DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Trần Thị B",
            RecipientPhone: "0912345678",
            CompanyName: "Công Ty Thực Phẩm Xanh Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: DateTime.UtcNow.AddDays(2),
            PaymentMethod: "SePay",
            OrderNotes: "Xe lạnh",
            RequestKey: "REQ-UTC03",
            VoucherCode: "B2B10");

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(100000m, result.Data!.UnitPrice);
        Assert.Equal(60000000m, result.Data.Subtotal);
        Assert.Equal(750000m, result.Data.DeliveryFee); // ceil(600/100) * 125,000
        Assert.Equal(500000m, result.Data.VoucherDiscount); // capped at MaxDiscountAmount
        Assert.Equal("B2B10", result.Data.VoucherCode);
        Assert.Equal(60250000m, result.Data.FinalAmount);

        var persistedOrder = Assert.Single(repo.Orders);
        var redemption = Assert.Single(persistedOrder.VoucherRedemptions);
        Assert.Equal(77L, redemption.VoucherId);
        Assert.Equal("Reserved", redemption.Status);
        Assert.Equal(500000m, redemption.DiscountSnapshot);
        Assert.Contains("[Hóa đơn DN: Công Ty Thực Phẩm Xanh Á Châu - MST: 0101234561]", persistedOrder.OrderNotes);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC04] ConfirmSePayWholesaleOrderAsync returns 200 Paid when a captured SePay transaction exists")]
    public async Task ConfirmSePayWholesaleOrderAsync_CapturedPayment_ReturnsPaidOrder()
    {
        var (repo, _, _, _) = SetupTestData();
        var order = new Order
        {
            OrderId = 1,
            BuyerUserId = 20,
            OrderType = "Wholesale",
            OrderCode = "WS-20261212-1001",
            OrderStatus = "Pending",
            TotalAmount = 6250000m,
            DeliveryFee = 150000m,
            FinalAmount = 6400000m,
            PaymentMethod = "SePay"
        };
        order.PaymentTransactions.Add(new PaymentTransaction
        {
            TransactionCode = "SEPAY-WS-1",
            GatewayProvider = "SePay",
            Amount = 6400000m,
            PaymentStatus = "Success",
            PaidAt = DateTime.UtcNow
        });
        repo.Orders.Add(order);

        var service = new WholesaleOrderService(repo);
        var result = await service.ConfirmSePayWholesaleOrderAsync("WS-20261212-1001", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Equal("Paid", result.Data!.PaymentStatus);
        Assert.Equal("WS-20261212-1001", result.Data.OrderCode);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC05] Expired unpaid wholesale order auto-cancels and releases reserved batch stock and voucher")]
    public async Task CancelExpiredWholesaleOrderAsync_ExpiredUnpaidOrder_CancelsAndReleasesStockAndVoucher()
    {
        var (repo, _, _, _) = SetupTestData();
        var batch = new HarvestBatch
        {
            HarvestBatchId = 201,
            ProductId = 100,
            BatchCode = "BATCH-CC-01",
            AvailableQuantity = 200m,
            ReservedQuantity = 100m,
            Status = "InStock"
        };
        var allocation = new OrderItemBatchAllocation
        {
            HarvestBatchId = 201,
            HarvestBatch = batch,
            AllocatedQuantity = 100m,
            AllocationStatus = "Reserved"
        };
        var item = new OrderItem { ProductId = 100, Quantity = 100m, ItemStatus = "Allocated" };
        item.OrderItemBatchAllocations.Add(allocation);
        var sellerOrder = new SellerOrder { FarmerProfileId = 1, Status = "Pending" };
        sellerOrder.OrderItems.Add(item);

        var order = new Order
        {
            OrderId = 2,
            BuyerUserId = 20,
            OrderType = "Wholesale",
            OrderCode = "WS-20261212-1002",
            OrderStatus = "Pending",
            FinalAmount = 10250000m,
            PaymentMethod = "SePay",
            ReservationExpiresAt = DateTime.UtcNow.AddMinutes(-5)
        };
        order.SellerOrders.Add(sellerOrder);
        order.VoucherRedemptions.Add(new VoucherRedemption { VoucherId = 77, Status = "Reserved", DiscountSnapshot = 200000m });
        FinancePaymentRules.AddSePayRequest(order);
        repo.Orders.Add(order);

        var service = new WholesaleOrderService(repo);
        var result = await service.CancelExpiredWholesaleOrderAsync("WS-20261212-1002", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("Cancelled", result.Data!.OrderStatus);
        Assert.Equal("Cancelled", result.Data.PaymentStatus);
        Assert.Equal("Cancelled", sellerOrder.Status);
        Assert.Equal("Released", allocation.AllocationStatus);
        Assert.Equal(300m, batch.AvailableQuantity);
        Assert.Equal(0m, batch.ReservedQuantity);
        Assert.Equal("Released", order.VoucherRedemptions.Single().Status);
        Assert.Equal("Expired", order.PaymentTransactions.Single().PaymentStatus);
        Assert.Equal(1, repo.SaveChangesCalls);
        Assert.Single(repo.Notifications);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC06] Suspended buyer account is blocked with 403 without creating an order")]
    public async Task CreateWholesaleOrderAsync_SuspendedBuyer_Returns403WithoutCreatingOrder()
    {
        var (repo, _, buyerUser, _) = SetupTestData();
        buyerUser.Status = "Suspended";
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 100m,
            WarehouseAddress: "Kho Tân Bình",
            ProvinceCode: null, ProvinceName: null, DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Nguyễn Văn A",
            RecipientPhone: "0901234567",
            CompanyName: "Công Ty Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: null,
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: null);

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(403, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal("Tài khoản người mua không hợp lệ hoặc đã bị khóa.", result.Message);
        Assert.Equal(0, repo.CreateOrderCalls);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC07] Buyer without Approved corporate KYC is blocked with 403 and no stock is reserved")]
    public async Task CreateWholesaleOrderAsync_KycNotApproved_AF1_Returns403WithoutReservingStock()
    {
        var (repo, _, _, buyerKyc) = SetupTestData(batch1Qty: 500m);
        buyerKyc.VerificationStatus = "Pending";
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 200m,
            WarehouseAddress: "Kho Tân Bình",
            ProvinceCode: null, ProvinceName: null, DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Trần Doanh Nghiệp",
            RecipientPhone: "0912345678",
            CompanyName: "Công Ty Thực Phẩm Xanh",
            TaxCode: "0312345678",
            ExpectedDeliveryDate: null,
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: null);

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(403, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Contains("KYC", result.Message);
        Assert.Equal(500m, repo.ProductBatches[100][0].AvailableQuantity);
        Assert.Equal(0, repo.CreateOrderCalls);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC08] Missing mandatory delivery address or corporate tax code returns 400 without reserving stock")]
    public async Task CreateWholesaleOrderAsync_MissingDeliveryOrInvoice_AF3_Returns400()
    {
        var (repo, _, _, _) = SetupTestData(batch1Qty: 500m);
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 200m,
            WarehouseAddress: "",
            ProvinceCode: null, ProvinceName: null, DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Trần Doanh Nghiệp",
            RecipientPhone: "0912345678",
            CompanyName: "",
            TaxCode: "",
            ExpectedDeliveryDate: null,
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: null);

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(400, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Contains("đầy đủ thông tin", result.Message);
        Assert.Equal(500m, repo.ProductBatches[100][0].AvailableQuantity);
        Assert.Equal(0, repo.CreateOrderCalls);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC09] Quantity exceeding available stock is rejected with 400 and invariant formatted stock limit")]
    public async Task CreateWholesaleOrderAsync_QuantityExceedingAvailableStock_AF2_Returns400()
    {
        var (repo, _, _, _) = SetupTestData(moq: 100m, batch1Qty: 400m);
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 500m,
            WarehouseAddress: "Kho Tân Bình, TP.HCM",
            ProvinceCode: null, ProvinceName: null, DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Nguyễn Văn A",
            RecipientPhone: "0901234567",
            CompanyName: "Công Ty Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: null,
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: null);

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(400, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Contains("100", result.Message);
        Assert.Contains("400", result.Message);
        Assert.Equal(400m, repo.ProductBatches[100][0].AvailableQuantity);
        Assert.Equal(0, repo.CreateOrderCalls);
    }

    [Fact(DisplayName = "[UC-WB-03 UTC10] Boundary order at exact MOQ and exact remaining stock reserves entire batch to zero")]
    public async Task CreateWholesaleOrderAsync_ExactMoqAndExactRemainingStock_BoundarySucceeds()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 125000m, moq: 50m, batch1Qty: 50m);
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 50m,
            WarehouseAddress: "Kho Tân Bình, TP.HCM",
            ProvinceCode: "79", ProvinceName: "TP.HCM",
            DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Nguyễn Văn A",
            RecipientPhone: "0901234567",
            CompanyName: "Công Ty Thực Phẩm Xanh Á Châu",
            TaxCode: "0101234561",
            ExpectedDeliveryDate: DateTime.UtcNow.AddDays(2),
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: "REQ-UTC10");

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(125000m, result.Data!.UnitPrice);
        Assert.Equal(6250000m, result.Data.Subtotal);
        Assert.Equal(150000m, result.Data.DeliveryFee); // Math.Max(150_000, ceil(50/100) * 125_000)
        Assert.Equal(6400000m, result.Data.FinalAmount);
        Assert.Equal(0m, repo.ProductBatches[100][0].AvailableQuantity);
        Assert.Equal(50m, repo.ProductBatches[100][0].ReservedQuantity);
        Assert.Equal(1, repo.CreateOrderCalls);
    }

    [Fact]
    public async Task GetWholesaleProductInfoAsync_ApprovedKyc_ReturnsFullInfoAndSingleMoqTier()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 30000m, moq: 100m, batch1Qty: 500m, batch2Qty: 1000m);
        var service = new WholesaleOrderService(repo);

        var result = await service.GetWholesaleProductInfoAsync(100, 20, default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal("Cà Chua Beef Xuất Khẩu", result.Data!.ProductName);
        Assert.Equal(100m, result.Data.WholesaleMinQuantity);
        Assert.Equal(30000m, result.Data.WholesalePrice);
        Assert.Equal(1500m, result.Data.AvailableStock);
        Assert.True(result.Data.BuyerKyc.IsApprovedKyc);
        Assert.Equal("Công Ty Thực Phẩm Xanh Á Châu", result.Data.BuyerKyc.CompanyName);
        var tier = Assert.Single(result.Data.PriceTiers);
        Assert.Equal(0m, tier.DiscountPercent);
        Assert.Equal(30000m, tier.UnitPrice);
    }

    [Fact]
    public async Task GetWholesaleProductInfoAsync_ProductNotWholesaleEligible_Fails()
    {
        var (repo, product, _, _) = SetupTestData();
        product.WholesalePrice = null;
        var service = new WholesaleOrderService(repo);

        var result = await service.GetWholesaleProductInfoAsync(100, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(400, result.StatusCode);
    }

    [Fact]
    public async Task CalculatePricingAsync_ValidQuantity_ReturnsWholesaleUnitPriceAndSubtotal()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 30000m, moq: 100m, batch1Qty: 1500m);
        var service = new WholesaleOrderService(repo);

        var result = await service.CalculatePricingAsync(new WholesalePriceCalculationRequest(100, 300m), default);

        Assert.True(result.IsSuccess);
        Assert.True(result.Data!.IsValidQuantity);
        Assert.Equal(30000m, result.Data.AppliedUnitPrice);
        Assert.Equal(0m, result.Data.TierDiscountPercent);
        Assert.Equal(9000000m, result.Data.LineSubtotal);
    }

    [Fact]
    public async Task CalculatePricingAsync_IneligibleVoucher_AF4_ReturnsWarningWithZeroDiscount()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 30000m, moq: 100m, batch1Qty: 1500m);
        var service = new WholesaleOrderService(repo);

        var result = await service.CalculatePricingAsync(
            new WholesalePriceCalculationRequest(100, 150m, VoucherCode: "INVALID_CODE"),
            default);

        Assert.True(result.IsSuccess);
        Assert.Equal(0m, result.Data!.VoucherDiscount);
        Assert.Null(result.Data.AppliedVoucherCode);
        Assert.NotNull(result.Data.VoucherWarning);
    }

    [Fact]
    public async Task CalculatePricingAsync_QuantityBelowMoq_AF2_ReturnsInvalid()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 30000m, moq: 100m, batch1Qty: 1500m);
        var service = new WholesaleOrderService(repo);

        var result = await service.CalculatePricingAsync(new WholesalePriceCalculationRequest(100, 50m), default);

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.IsValidQuantity);
        Assert.NotNull(result.Data.ErrorMessage);
        Assert.Contains("100", result.Data.ErrorMessage);
    }

    [Fact]
    public async Task CalculatePricingAsync_QuantityExceedingStock_AF2_ReturnsInvalidWithInvariantNumber()
    {
        var (repo, _, _, _) = SetupTestData(wholesalePrice: 30000m, moq: 100m, batch1Qty: 500m, batch2Qty: 1000m);
        var service = new WholesaleOrderService(repo);

        var result = await service.CalculatePricingAsync(new WholesalePriceCalculationRequest(100, 2000m), default);

        Assert.True(result.IsSuccess);
        Assert.False(result.Data!.IsValidQuantity);
        Assert.NotNull(result.Data.ErrorMessage);
        Assert.Contains("1,500", result.Data.ErrorMessage);
    }

    [Fact]
    public async Task CreateWholesaleOrderAsync_StockOut_AF2_Fails()
    {
        var (repo, _, _, _) = SetupTestData();
        repo.ProductBatches[100].Clear();
        var service = new WholesaleOrderService(repo);

        var request = new CreateWholesaleOrderRequest(
            ProductId: 100,
            Quantity: 200m,
            WarehouseAddress: "Kho Tân Bình",
            ProvinceCode: null, ProvinceName: null, DistrictCode: null, DistrictName: null, WardCode: null, WardName: null,
            RecipientName: "Trần Doanh Nghiệp",
            RecipientPhone: "0912345678",
            CompanyName: "Công Ty Xanh",
            TaxCode: "0312345678",
            ExpectedDeliveryDate: null,
            PaymentMethod: "SePay",
            OrderNotes: null,
            RequestKey: null);

        var result = await service.CreateWholesaleOrderAsync(request, 20, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(400, result.StatusCode);
        Assert.Contains("hết hàng", result.Message);
    }
}
