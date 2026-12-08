using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Interfaces;

/// <summary>Persistence of UC-FAR-05 / UC-RC-09 retail pre-orders.</summary>
public interface IPreOrderRepository
{
    Task<User?> UserAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Farmer profile of a user, with the user.</summary>
    Task<FarmerProfile?> FarmerByUserAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Approved products of the farm.</summary>
    Task<IReadOnlyList<Product>> FarmerProductsAsync(long farmerProfileId, CancellationToken cancellationToken);

    /// <summary>Crop seasons of the farm, with their product.</summary>
    Task<IReadOnlyList<CropSeason>> FarmerSeasonsAsync(long farmerProfileId, CancellationToken cancellationToken);

    /// <summary>Offtake contract lines that hold capacity of the season (BR-CAP-01).</summary>
    Task<IReadOnlyList<ContractLine>> OfftakeCommitmentsAsync(long cropSeasonId, CancellationToken cancellationToken);

    /// <summary>BR-CAP-01: takes an update lock on the season row until the current transaction ends.</summary>
    Task LockSeasonAsync(long cropSeasonId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>BR-CAP-01: as <see cref="LockSeasonAsync"/>, for the season of a campaign.</summary>
    Task LockCampaignSeasonAsync(long campaignId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Campaigns of the season, with product and reservations.</summary>
    Task<IReadOnlyList<PreOrderCampaign>> SeasonCampaignsAsync(long cropSeasonId, CancellationToken cancellationToken);

    Task<(IReadOnlyList<PreOrderCampaign> Items, int Total)> SearchCampaignsAsync(long farmerProfileId,
        PreOrderCampaignQuery query, CancellationToken cancellationToken);

    /// <summary>Tracked campaign of the farm with product, crop season and reservations.</summary>
    Task<PreOrderCampaign?> FarmerCampaignAsync(long farmerProfileId, long campaignId,
        CancellationToken cancellationToken);

    /// <summary>True when the product has another Upcoming or Active campaign (BR-PRE-01).</summary>
    Task<bool> ProductHasOpenCampaignAsync(long productId, long? exceptCampaignId,
        CancellationToken cancellationToken);

    /// <summary>Tracked pre-orders of a campaign with seller orders, items, reservations, payments and refunds.</summary>
    Task<IReadOnlyList<Order>> CampaignOrdersAsync(long campaignId, CancellationToken cancellationToken);

    /// <summary>All pre-orders sold by the farm, with buyer, payments and campaign.</summary>
    Task<IReadOnlyList<Order>> FarmerPreOrdersAsync(long farmerProfileId, CancellationToken cancellationToken);

    /// <summary>Paid pre-orders per campaign (Awaiting Harvest or later, not cancelled).</summary>
    Task<IReadOnlyDictionary<long, int>> PaidPreOrderCountsAsync(IReadOnlyCollection<long> campaignIds,
        CancellationToken cancellationToken);

    /// <summary>Default refund account of the user with an active bank.</summary>
    Task<UserBankAccount?> RefundAccountAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Tracked campaign for sale with product (farm, user, category, images), season and reservations.</summary>
    Task<PreOrderCampaign?> CampaignForSaleAsync(long campaignId, CancellationToken cancellationToken);

    /// <summary>Most recent Upcoming, Active or Closed campaign of a product, read-only.</summary>
    Task<PreOrderCampaign?> LatestCampaignForProductAsync(long productId, CancellationToken cancellationToken);

    /// <summary>Stock that a retail checkout could reserve today.</summary>
    Task<decimal> AvailableStockAsync(long productId, DateOnly today, CancellationToken cancellationToken);

    Task<bool> IsCategoryArchivedAsync(long categoryId, CancellationToken cancellationToken);

    /// <summary>Quantity the customer already holds in the campaign: paid, or unpaid and not yet expired.</summary>
    Task<decimal> CustomerOpenQuantityAsync(long buyerUserId, long campaignId, DateTime nowUtc,
        CancellationToken cancellationToken);

    Task<Order?> ExistingOrderAsync(long buyerUserId, string requestKey, Guid quoteId,
        CancellationToken cancellationToken);

    Task<RetailCheckoutQuote?> QuoteAsync(Guid quoteId, long buyerUserId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Order>> BuyerPreOrdersAsync(long buyerUserId, CancellationToken cancellationToken);

    /// <summary>Tracked pre-order of the buyer with items, reservation, campaign, payments and refunds.</summary>
    Task<Order?> BuyerPreOrderAsync(long buyerUserId, long orderId, CancellationToken cancellationToken);

    /// <summary>Tracked Upcoming and Active campaigns, with product and farm (JOB-14).</summary>
    Task<IReadOnlyList<PreOrderCampaign>> OpenCampaignsAsync(CancellationToken cancellationToken);

    /// <summary>Tracked campaign of the product and crop season that still keeps its harvest for pre-orders
    /// (PreOrderRules.HoldsStock), newest first.</summary>
    Task<PreOrderCampaign?> StockHoldCampaignAsync(long productId, long cropSeasonId,
        CancellationToken cancellationToken);

    /// <summary>Tracked paid pre-orders still Awaiting Harvest whose last delivery day (Giao đến) is today.</summary>
    Task<IReadOnlyList<Order>> DueTodayPreOrdersAsync(DateOnly today, CancellationToken cancellationToken);

    /// <summary>Tracked harvest batches with a quantity still kept for the campaign's pre-orders.</summary>
    Task<IReadOnlyList<HarvestBatch>> HeldBatchesAsync(long campaignId, CancellationToken cancellationToken);

    /// <summary>Tracked harvest batches of the product and crop season with stock a checkout could reserve today or
    /// a quantity kept for pre-orders, oldest harvest first (BR-PRE-04).</summary>
    Task<IReadOnlyList<HarvestBatch>> SeasonBatchesAsync(long productId, long cropSeasonId, DateOnly today,
        CancellationToken cancellationToken);

    /// <summary>Tracked Awaiting Harvest pre-orders whose delivery-to day is before <paramref name="today"/> (JOB-15),
    /// with their campaign.</summary>
    Task<IReadOnlyList<Order>> LatePreOrdersAsync(DateOnly today, CancellationToken cancellationToken);

    /// <summary>Notification keys (PayloadJson) among <paramref name="keys"/> that were already sent.</summary>
    Task<IReadOnlySet<string>> SentNoticeKeysAsync(IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken);

    /// <summary>Tracked Fulfilling campaigns with product and farm, and the order statuses of their pre-orders.</summary>
    Task<IReadOnlyList<(PreOrderCampaign Campaign, IReadOnlyList<string> OrderStatuses)>> FulfillingCampaignsAsync(
        CancellationToken cancellationToken);

    void AddMovement(InventoryMovement movement);

    void AddCampaign(PreOrderCampaign campaign);

    void AddQuote(RetailCheckoutQuote quote);

    void AddOrder(Order order);

    void AddNotification(Notification notification);

    void AddAudit(AuditLog audit);
}
