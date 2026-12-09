using AgriSustain.Application.DTOs.Checkout;

namespace AgriSustain.Application.DTOs.PreOrders;

// ---------- UC-FAR-05 Manage Pre-Order Campaign ----------

/// <summary>Create or edit a campaign. Open = false keeps a new campaign as Draft (MSG196).</summary>
public sealed record PreOrderCampaignSaveRequest(
    string? CampaignName,
    long ProductId,
    long CropSeasonId,
    decimal PreOrderPrice,
    decimal TargetQuantity,
    decimal MaxPerCustomer,
    DateOnly StartDate,
    DateOnly CutOffDate,
    DateOnly DeliveryFrom,
    DateOnly DeliveryTo,
    bool Open,
    string? Version);

public sealed record PreOrderCampaignCloseRequest(string? Version);

public sealed record PreOrderRescheduleRequest(DateOnly DeliveryFrom, DateOnly DeliveryTo, string? Reason,
    string? Version);

public sealed record PreOrderCampaignCancelRequest(string? Reason, string? Version);

/// <summary>BR-PRE-04: LastHarvest = true serves pre-orders in part and refunds every quantity not served.</summary>
public sealed record PreOrderAllocateRequest(bool LastHarvest, string? Version);

/// <summary>AvailableQuantity = what the campaign can allocate; HeldQuantity = part of it kept off the marketplace.</summary>
public sealed record PreOrderBatchRow(long HarvestBatchId, string BatchCode, DateOnly? ActualHarvestDate,
    decimal AvailableQuantity, decimal HeldQuantity = 0);

/// <summary>Open the harvest kept for the campaign for ordinary sale.</summary>
public sealed record PreOrderReleaseStockRequest(string? Version);

/// <summary>What an allocation would use and serve now.</summary>
public sealed record PreOrderAllocationPreview(decimal AvailableQuantity, decimal WaitingQuantity, int WaitingOrders,
    decimal ServedNow, int ServedOrdersNow, string Unit, IReadOnlyList<PreOrderBatchRow> Batches,
    string? SeasonStatus = null, long? CropSeasonId = null, IReadOnlyList<PreOrderQueueRow>? Queue = null);

/// <summary>A paid pre-order waiting for harvest, earliest payment first (Position 1).</summary>
public sealed record PreOrderQueueRow(long OrderId, string OrderCode, string CustomerName, decimal Quantity,
    DateTime? PaidAt, int Position, decimal Kept = 0, decimal Need = 0, string? Proposal = null,
    DateOnly? ProposalDate = null, DateTime? ReplyBy = null, bool Late = false, DateOnly? HardDeadline = null);

/// <summary>Keep what is in stock for a pre-order inside the delivery window (no notice to the customer).</summary>
public sealed record PreOrderKeepRequest(string? Version);

/// <summary>Late-delivery proposal: keep what is in stock and promise the whole quantity on DeliveryDate (≤ Giao đến + 3).</summary>
public sealed record PreOrderProposeRequest(DateOnly DeliveryDate, string? Note, string? Version);

/// <summary>Customer's choice on a late pre-order: Wait (only on a proposal), Partial (take the part kept, shortfall
/// refunded) or Cancel (100% refund).</summary>
public sealed record PreOrderProposalReplyRequest(string Choice);

/// <summary>The farm's "deliver later" proposal as the customer sees it.</summary>
public sealed record MyPreOrderProposal(decimal KeptQuantity, decimal OrderedQuantity, DateOnly DeliveryDate,
    string? Note, string Decision, DateTime ReplyBy, decimal PartialRefund);

public sealed record PreOrderCampaignQuery(string? Keyword, string? Status, long? ProductId, int Page = 1,
    int PageSize = 10);

public sealed record PreOrderProductOption(long ProductId, string ProductName, string Unit,
    decimal BaseRetailPrice, bool HasOpenCampaign);

/// <summary>Crop season with the target it can still accept (BR-PRE-02), in the product unit.</summary>
public sealed record PreOrderSeasonOption(long CropSeasonId, string SeasonName, long ProductId, string Status,
    DateOnly EstimatedHarvestDate, decimal EstimatedYield, string YieldUnit, decimal OfftakeCommitted,
    decimal OtherCampaigns, decimal MaxTarget);

public sealed record PreOrderCampaignOptions(IReadOnlyList<PreOrderProductOption> Products,
    IReadOnlyList<PreOrderSeasonOption> Seasons, string? Message);

public sealed record PreOrderCampaignDto(
    long Id,
    string CampaignName,
    long ProductId,
    string ProductName,
    string Unit,
    long CropSeasonId,
    string SeasonName,
    DateOnly EstimatedHarvestDate,
    string Status,
    decimal PreOrderPrice,
    decimal TargetQuantity,
    decimal CommittedQuantity,
    decimal HeldQuantity,
    decimal RemainingQuantity,
    decimal? MaxPerCustomer,
    DateOnly StartDate,
    DateOnly CutOffDate,
    DateOnly? DeliveryFrom,
    DateOnly? DeliveryTo,
    bool Rescheduled,
    string? RescheduleReason,
    string? CancelReason,
    int PaidPreOrders,
    string Version,
    IReadOnlyList<string> Actions,
    DateTime? StockReleasedAt = null);

public sealed record PreOrderCampaignPage(IReadOnlyList<PreOrderCampaignDto> Items, int Total, int Page,
    int PageSize);

public sealed record CampaignPreOrderRow(long OrderId, string OrderCode, string CustomerName, decimal Quantity,
    decimal Amount, DateTime OrderDate, DateTime? PaidAt, string Status, string ReservationStatus);

public sealed record PreOrderCampaignDetail(PreOrderCampaignDto Campaign, IReadOnlyList<CampaignPreOrderRow> PreOrders);

/// <summary>Farmer "Pre-orders" list across all campaigns (filter group from PreOrderRules.OrderGroups).</summary>
public sealed record FarmerPreOrderQuery(string? Keyword, string? Group, long? CampaignId, int Page = 1,
    int PageSize = 10);

public sealed record FarmerPreOrderRow(long OrderId, string OrderCode, long SellerOrderId, string SellerOrderCode,
    long CampaignId, string CampaignName, string ProductName, string Unit, string CustomerName, decimal Quantity,
    decimal Amount, DateTime OrderDate, DateTime? PaidAt, string Status, string Group, DateOnly? DeliveryFrom,
    DateOnly? DeliveryTo, int? QueuePosition = null, string? CancelRequestStatus = null);

public sealed record FarmerPreOrderPage(IReadOnlyList<FarmerPreOrderRow> Items, int Total, int Page, int PageSize,
    IReadOnlyDictionary<string, int> Counts);

public sealed record PreOrderActionResult(string Message, PreOrderCampaignDto Campaign, int AffectedOrders = 0);

// ---------- UC-RC-09 Place and Manage Pre-Order ----------

/// <summary>What the product page and the pre-order screen show about a product's campaign (MSG205 / MSG207).</summary>
public sealed record PublicPreOrderCampaign(
    long CampaignId,
    string CampaignName,
    long ProductId,
    string ProductName,
    string Unit,
    string FarmName,
    string? ImageUrl,
    string SeasonName,
    string Status,
    bool CanPreOrder,
    bool ProductInStock,
    decimal PreOrderPrice,
    decimal RemainingQuantity,
    decimal? MaxPerCustomer,
    DateOnly CutOffDate,
    DateOnly? DeliveryFrom,
    DateOnly? DeliveryTo,
    bool Rescheduled,
    string Badge,
    string? Message);

public sealed record PreOrderQuoteRequest(long CampaignId, decimal Quantity, CheckoutAddress Address,
    string DeliveryMethod, string? Notes);

/// <summary>Accepted pre-order summary, stored as a RetailCheckoutQuote with Kind = "PreOrder".</summary>
public sealed record PreOrderQuoteDto(
    Guid Id,
    string Kind,
    PreOrderQuoteRequest Input,
    long FarmerId,
    string FarmName,
    string ProductName,
    string Unit,
    decimal UnitPrice,
    decimal Subtotal,
    decimal DeliveryFee,
    decimal Total,
    DateOnly? DeliveryFrom,
    DateOnly? DeliveryTo,
    DateOnly CutOffDate,
    DateTimeOffset ExpiresAt,
    string CancellationPolicy);

public sealed record CancelPreOrderRequest(bool Confirmed, decimal? ExpectedRefund);

public sealed record MyPreOrderDto(
    long OrderId,
    string OrderCode,
    string OrderStatus,
    long CampaignId,
    string CampaignName,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal DeliveryFee,
    decimal FinalAmount,
    DateTime OrderDate,
    DateOnly CutOffDate,
    DateOnly? DeliveryFrom,
    DateOnly? DeliveryTo,
    bool Rescheduled,
    string? RescheduleReason,
    bool Late,
    bool CanCancel,
    int RefundPercent,
    decimal RefundAmount,
    DateTimeOffset? PaymentExpiresAt,
    MyPreOrderProposal? Proposal = null,
    decimal KeptQuantity = 0,
    bool LateChoice = false,
    DateOnly? HardDeadline = null,
    decimal PartialRefund = 0,
    string? CancelRequestStatus = null);

public sealed record PreOrderCancelResult(string Message, long OrderId, decimal RefundAmount, int RefundPercent,
    decimal Compensation);
