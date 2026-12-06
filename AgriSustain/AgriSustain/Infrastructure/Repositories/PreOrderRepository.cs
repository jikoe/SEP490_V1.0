using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace AgriSustain.Infrastructure.Repositories;

public sealed class PreOrderRepository(AgriSustainContext context) : IPreOrderRepository
{
    public Task<User?> UserAsync(long userId, CancellationToken cancellationToken) =>
        context.Users.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);

    public Task<FarmerProfile?> FarmerByUserAsync(long userId, CancellationToken cancellationToken) =>
        context.FarmerProfiles.AsNoTracking().Include(x => x.User)
            .SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<Product>> FarmerProductsAsync(long farmerProfileId,
        CancellationToken cancellationToken) =>
        await context.Products.AsNoTracking()
            .Where(x => x.FarmerProfileId == farmerProfileId && x.ApprovalStatus == "Approved")
            .OrderBy(x => x.ProductName).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CropSeason>> FarmerSeasonsAsync(long farmerProfileId,
        CancellationToken cancellationToken) =>
        await context.CropSeasons.AsNoTracking().Include(x => x.Product)
            .Where(x => x.FarmerProfileId == farmerProfileId)
            .OrderBy(x => x.EstimatedHarvestDate).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ContractLine>> OfftakeCommitmentsAsync(long cropSeasonId,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        // Same filter as FarmerOfftakeContractRepository "others": the current version of a contract the Farmer
        // confirmed or that is running, and not closed in any way.
        return await context.ContractLines.AsNoTracking()
            .Where(x => x.CropSeasonId == cropSeasonId
                && x.ContractVersion.VersionNo == x.B2bcontract.CurrentVersionNo
                && (x.B2bcontract.Status == "Active" || x.B2bcontract.Status == "AwaitingDeposit"
                    || x.ContractVersion.ContractSignatures.Any(s =>
                        s.PartyRole == "Farmer" && s.ConfirmationStatus == "Confirmed"))
                && x.B2bcontract.Status != "Rejected" && x.B2bcontract.Status != "Expired"
                && x.B2bcontract.Status != "Cancelled" && x.B2bcontract.Status != "Closed"
                && x.B2bcontract.Status != "Completed"
                && (x.ContractVersion.VersionStatus != "Pending"
                    || (x.ContractVersion.ResponseDueAtUtc ?? x.ContractVersion.ReplyByUtc) == null
                    || (x.ContractVersion.ResponseDueAtUtc ?? x.ContractVersion.ReplyByUtc) > now))
            .Include(x => x.B2bcontract).Include(x => x.ContractMilestones)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PreOrderCampaign>> SeasonCampaignsAsync(long cropSeasonId,
        CancellationToken cancellationToken) =>
        await context.PreOrderCampaigns.AsNoTracking()
            .Where(x => x.CropSeasonId == cropSeasonId)
            .Include(x => x.Product).Include(x => x.PreOrderReservations)
            .AsSplitQuery().ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<PreOrderCampaign> Items, int Total)> SearchCampaignsAsync(
        long farmerProfileId, PreOrderCampaignQuery query, CancellationToken cancellationToken)
    {
        var rows = context.PreOrderCampaigns.AsNoTracking()
            .Where(x => x.Product.FarmerProfileId == farmerProfileId);
        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var keyword = query.Keyword.Trim();
            rows = rows.Where(x => x.CampaignName.Contains(keyword) || x.Product.ProductName.Contains(keyword));
        }
        var statuses = PreOrderRules.FilterStatuses(query.Status) ?? [];
        if (statuses.Length > 0)
        {
            rows = rows.Where(x => statuses.Contains(x.Status));
        }
        if (query.ProductId is long productId)
        {
            rows = rows.Where(x => x.ProductId == productId);
        }
        var total = await rows.CountAsync(cancellationToken);
        var items = await rows.OrderByDescending(x => x.PreOrderCampaignId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Include(x => x.Product).Include(x => x.CropSeason).Include(x => x.PreOrderReservations)
            .AsSplitQuery().ToListAsync(cancellationToken);
        return (items, total);
    }

    public Task<PreOrderCampaign?> FarmerCampaignAsync(long farmerProfileId, long campaignId,
        CancellationToken cancellationToken) =>
        context.PreOrderCampaigns
            .Include(x => x.Product).Include(x => x.CropSeason).Include(x => x.PreOrderReservations)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.PreOrderCampaignId == campaignId
                && x.Product.FarmerProfileId == farmerProfileId, cancellationToken);

    public Task<bool> ProductHasOpenCampaignAsync(long productId, long? exceptCampaignId,
        CancellationToken cancellationToken) =>
        context.PreOrderCampaigns.AnyAsync(x => x.ProductId == productId
            && x.PreOrderCampaignId != (exceptCampaignId ?? 0)
            && (x.Status == PreOrderRules.Upcoming || x.Status == PreOrderRules.Active), cancellationToken);

    public async Task<IReadOnlyList<Order>> CampaignOrdersAsync(long campaignId,
        CancellationToken cancellationToken) =>
        await PreOrders(context.Orders)
            .Where(x => x.SellerOrders.Any(s => s.OrderItems.Any(i => i.PreOrderCampaignId == campaignId)))
            .Include(x => x.BuyerUser)
            .OrderBy(x => x.OrderId).AsSplitQuery().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Order>> FarmerPreOrdersAsync(long farmerProfileId,
        CancellationToken cancellationToken) =>
        await PreOrders(context.Orders)
            .Where(x => x.SellerOrders.Any(s => s.FarmerProfileId == farmerProfileId))
            .Include(x => x.BuyerUser)
            .OrderByDescending(x => x.OrderId).AsSplitQuery().ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<long, int>> PaidPreOrderCountsAsync(
        IReadOnlyCollection<long> campaignIds, CancellationToken cancellationToken)
    {
        if (campaignIds.Count == 0)
        {
            return new Dictionary<long, int>();
        }
        return await context.PreOrderReservations.AsNoTracking()
            .Where(x => campaignIds.Contains(x.PreOrderCampaignId) && x.ReservationStatus == PreOrderRules.Confirmed)
            .GroupBy(x => x.PreOrderCampaignId)
            .Select(x => new { x.Key, Count = x.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
    }

    public Task<UserBankAccount?> RefundAccountAsync(long userId, CancellationToken cancellationToken) =>
        context.UserBankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == userId && x.IsDefault && x.BankCodeNavigation.IsActive,
                cancellationToken);

    public Task<PreOrderCampaign?> CampaignForSaleAsync(long campaignId, CancellationToken cancellationToken) =>
        context.PreOrderCampaigns
            .Include(x => x.Product).ThenInclude(x => x.Category)
            .Include(x => x.Product).ThenInclude(x => x.ProductImages)
            .Include(x => x.Product).ThenInclude(x => x.FarmerProfile).ThenInclude(x => x.User)
            .Include(x => x.CropSeason).Include(x => x.PreOrderReservations)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.PreOrderCampaignId == campaignId, cancellationToken);

    public Task<PreOrderCampaign?> LatestCampaignForProductAsync(long productId,
        CancellationToken cancellationToken) =>
        context.PreOrderCampaigns.AsNoTracking()
            .Where(x => x.ProductId == productId && (x.Status == PreOrderRules.Upcoming
                || x.Status == PreOrderRules.Active || x.Status == PreOrderRules.Closed))
            .Include(x => x.Product).ThenInclude(x => x.Category)
            .Include(x => x.Product).ThenInclude(x => x.ProductImages)
            .Include(x => x.Product).ThenInclude(x => x.FarmerProfile).ThenInclude(x => x.User)
            .Include(x => x.CropSeason).Include(x => x.PreOrderReservations)
            .OrderByDescending(x => x.Status == PreOrderRules.Active)
            .ThenByDescending(x => x.PreOrderCampaignId)
            .AsSplitQuery().FirstOrDefaultAsync(cancellationToken);

    public async Task<decimal> AvailableStockAsync(long productId, DateOnly today,
        CancellationToken cancellationToken) =>
        // Same test as HarvestBatch.IsReservableForCheckout.
        await context.HarvestBatches.AsNoTracking()
            .Where(x => x.ProductId == productId && (x.Status == "Available" || x.Status == "InStock")
                && x.ActualHarvestDate != null && x.StockEnteredAt != null
                && (x.ExpirationDate == null || x.ExpirationDate >= today) && x.AvailableQuantity > 0)
            .SumAsync(x => (decimal?)x.AvailableQuantity, cancellationToken) ?? 0;

    public Task<bool> IsCategoryArchivedAsync(long categoryId, CancellationToken cancellationToken) =>
        context.CategorySettings.AnyAsync(x => x.CategoryId == categoryId && x.IsArchived, cancellationToken);

    public async Task<decimal> CustomerOpenQuantityAsync(long buyerUserId, long campaignId, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        await context.PreOrderReservations.AsNoTracking()
            .Where(x => x.PreOrderCampaignId == campaignId
                && x.OrderItem.SellerOrder.Order.BuyerUserId == buyerUserId
                && (x.ReservationStatus == PreOrderRules.Confirmed
                    || x.ReservationStatus == PreOrderRules.Reserved && x.ExpiresAt > nowUtc))
            .SumAsync(x => (decimal?)x.Quantity, cancellationToken) ?? 0;

    public async Task<Order?> ExistingOrderAsync(long buyerUserId, string requestKey, Guid quoteId,
        CancellationToken cancellationToken)
    {
        var requested = await context.Orders.SingleOrDefaultAsync(x => x.BuyerUserId == buyerUserId
            && x.CheckoutRequestKey == requestKey, cancellationToken);
        return requested ?? await context.Orders.SingleOrDefaultAsync(x => x.BuyerUserId == buyerUserId
            && x.RetailQuoteId == quoteId, cancellationToken);
    }

    public Task<RetailCheckoutQuote?> QuoteAsync(Guid quoteId, long buyerUserId,
        CancellationToken cancellationToken) =>
        context.RetailCheckoutQuotes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.QuoteId == quoteId && x.BuyerUserId == buyerUserId, cancellationToken);

    public async Task<IReadOnlyList<Order>> BuyerPreOrdersAsync(long buyerUserId,
        CancellationToken cancellationToken) =>
        await PreOrders(context.Orders.AsNoTracking())
            .Where(x => x.BuyerUserId == buyerUserId)
            .OrderByDescending(x => x.OrderId).Take(100).AsSplitQuery().ToListAsync(cancellationToken);

    public Task<Order?> BuyerPreOrderAsync(long buyerUserId, long orderId, CancellationToken cancellationToken) =>
        PreOrders(context.Orders).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.OrderId == orderId && x.BuyerUserId == buyerUserId, cancellationToken);

    public async Task<IReadOnlyList<PreOrderCampaign>> OpenCampaignsAsync(CancellationToken cancellationToken) =>
        await context.PreOrderCampaigns
            .Where(x => x.Status == PreOrderRules.Upcoming || x.Status == PreOrderRules.Active)
            .Include(x => x.Product).ThenInclude(x => x.FarmerProfile)
            .OrderBy(x => x.PreOrderCampaignId).Take(200).ToListAsync(cancellationToken);

    public Task<PreOrderCampaign?> StockHoldCampaignAsync(long productId, long cropSeasonId,
        CancellationToken cancellationToken) =>
        // Same test as PreOrderRules.HoldsStock.
        context.PreOrderCampaigns
            .Where(x => x.ProductId == productId && x.CropSeasonId == cropSeasonId && x.StockReleasedAt == null
                && (x.Status == PreOrderRules.Upcoming || x.Status == PreOrderRules.Active
                    || x.Status == PreOrderRules.Closed || x.Status == PreOrderRules.Fulfilling))
            .OrderByDescending(x => x.PreOrderCampaignId).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestBatch>> HeldBatchesAsync(long campaignId,
        CancellationToken cancellationToken) =>
        await context.HarvestBatches
            .Where(x => x.PreOrderCampaignId == campaignId && x.PreOrderHeldQuantity > 0)
            .OrderBy(x => x.ActualHarvestDate).ThenBy(x => x.HarvestBatchId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestBatch>> SeasonBatchesAsync(long productId, long cropSeasonId,
        DateOnly today, CancellationToken cancellationToken) =>
        // Same test as HarvestBatch.IsReservableForCheckout, plus the quantity kept for pre-orders.
        await context.HarvestBatches
            .Where(x => x.ProductId == productId && x.CropSeasonId == cropSeasonId
                && (x.Status == "Available" || x.Status == "InStock")
                && x.ActualHarvestDate != null && x.StockEnteredAt != null
                && (x.ExpirationDate == null || x.ExpirationDate >= today)
                && (x.AvailableQuantity > 0 || x.PreOrderHeldQuantity > 0))
            .OrderBy(x => x.ActualHarvestDate).ThenBy(x => x.HarvestBatchId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Order>> LatePreOrdersAsync(DateOnly today, CancellationToken cancellationToken) =>
        await PreOrders(context.Orders)
            .Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest
                && x.SellerOrders.Any(s => s.OrderItems.Any(i => i.PreOrderCampaign != null
                    && i.PreOrderCampaign.DeliveryTo != null && i.PreOrderCampaign.DeliveryTo < today)))
            .OrderBy(x => x.OrderId).Take(200).AsSplitQuery().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Order>> DueTodayPreOrdersAsync(DateOnly today, CancellationToken cancellationToken) =>
        await PreOrders(context.Orders)
            .Where(x => x.OrderStatus == PreOrderRules.AwaitingHarvest
                && x.SellerOrders.Any(s => s.OrderItems.Any(i => i.PreOrderCampaign != null
                    && i.PreOrderCampaign.DeliveryTo == today)))
            .OrderBy(x => x.OrderId).Take(200).AsSplitQuery().ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<string>> SentNoticeKeysAsync(IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
        {
            return new HashSet<string>();
        }
        var sent = await context.Notifications.AsNoTracking()
            .Where(x => x.PayloadJson != null && keys.Contains(x.PayloadJson))
            .Select(x => x.PayloadJson!).ToListAsync(cancellationToken);
        return sent.ToHashSet();
    }

    public async Task<IReadOnlyList<(PreOrderCampaign Campaign, IReadOnlyList<string> OrderStatuses)>>
        FulfillingCampaignsAsync(CancellationToken cancellationToken)
    {
        var campaigns = await context.PreOrderCampaigns
            .Where(x => x.Status == PreOrderRules.Fulfilling)
            .Include(x => x.Product).ThenInclude(x => x.FarmerProfile)
            .OrderBy(x => x.PreOrderCampaignId).Take(200).ToListAsync(cancellationToken);
        var result = new List<(PreOrderCampaign, IReadOnlyList<string>)>();
        foreach (var campaign in campaigns)
        {
            var id = campaign.PreOrderCampaignId;
            var statuses = await context.SellerOrders.AsNoTracking()
                .Where(x => x.OrderItems.Any(i => i.PreOrderCampaignId == id))
                .Select(x => x.Status).ToListAsync(cancellationToken);
            result.Add((campaign, statuses));
        }
        return result;
    }

    public void AddMovement(InventoryMovement movement) => context.InventoryMovements.Add(movement);

    public void AddCampaign(PreOrderCampaign campaign) => context.PreOrderCampaigns.Add(campaign);

    public void AddQuote(RetailCheckoutQuote quote) => context.RetailCheckoutQuotes.Add(quote);

    public void AddOrder(Order order) => context.Orders.Add(order);

    public void AddNotification(Notification notification) => context.Notifications.Add(notification);

    public void AddAudit(AuditLog audit) => context.AuditLogs.Add(audit);

    /// <summary>Pre-orders with everything the screens, cancellation and refunds read.</summary>
    private static IQueryable<Order> PreOrders(IQueryable<Order> orders) =>
        orders.Where(x => x.IsPreOrder && x.OrderType == PreOrderRules.OrderType)
            .Include(x => x.PaymentTransactions).ThenInclude(x => x.RefundTransactions)
            .Include(x => x.SellerOrders).ThenInclude(x => x.OrderItems)
                .ThenInclude(x => x.PreOrderReservation!).ThenInclude(x => x.PreOrderCampaign)
                .ThenInclude(x => x.Product).ThenInclude(x => x.FarmerProfile)
            // Part kept for the customer by a "deliver later" proposal.
            .Include(x => x.SellerOrders).ThenInclude(x => x.OrderItems)
                .ThenInclude(x => x.OrderItemBatchAllocations).ThenInclude(x => x.HarvestBatch);
}
