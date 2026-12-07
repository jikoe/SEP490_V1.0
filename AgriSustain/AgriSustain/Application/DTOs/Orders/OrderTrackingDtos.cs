namespace AgriSustain.Application.DTOs.Orders;

public sealed record OrderQuery(
    string? Status,
    string? Keyword,
    int Page = 1,
    int PageSize = 10);

public sealed record OrderSummaryDto(
    long OrderId,
    string OrderCode,
    DateTimeOffset OrderDate,
    string OrderStatus,
    string? PaymentMethod,
    string? DeliveryMethod,
    decimal TotalAmount,
    decimal DeliveryFee,
    decimal DiscountAmount,
    decimal FinalAmount,
    string RecipientName,
    string RecipientPhone,
    string ShippingAddress,
    string? TrackingNumber,
    IReadOnlyList<SellerOrderGroupDto> SellerOrders,
    bool HasComplaints = false,
    bool ComplaintNeedsResponse = false,
    bool CanSubmitComplaint = false,
    bool CanRefuseDelivery = false);

public sealed record SellerOrderGroupDto(
    long SellerOrderId,
    long FarmerProfileId,
    string FarmName,
    string? FarmLocation,
    string SellerOrderCode,
    string Status,
    decimal FinalAmount,
    IReadOnlyList<OrderItemDetailDto> Items,
    string? CancelMode = null,
    string? CancelRequestStatus = null,
    string? CancelRequestReason = null);

public sealed record OrderItemDetailDto(
    long OrderItemId,
    long ProductId,
    string ProductName,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    decimal SubTotal,
    string? ImageUrl,
    bool IsReviewed,
    IReadOnlyList<OrderItemBatchDto> Batches);

public sealed record OrderDetailDto(
    long OrderId,
    string OrderCode,
    DateTimeOffset OrderDate,
    string OrderStatus,
    string? PaymentMethod,
    string? DeliveryMethod,
    decimal TotalAmount,
    decimal DeliveryFee,
    decimal DiscountAmount,
    decimal FinalAmount,
    string RecipientName,
    string RecipientPhone,
    string ShippingAddress,
    string? TrackingNumber,
    string PaymentStatus,
    DateTimeOffset? ExpectedDeliveryDate,
    IReadOnlyList<SellerOrderGroupDto> SellerOrders,
    IReadOnlyList<OrderStatusTimelineDto> Timeline,
    DateTimeOffset? DeliveredAt = null,
    DateTimeOffset? ReservationExpiresAt = null,
    IReadOnlyList<string>? AllowedActions = null,
    bool HasComplaints = false,
    bool ComplaintNeedsResponse = false,
    bool CanSubmitComplaint = false,
    bool CanRefuseDelivery = false);

/// <summary>Post-order actions shown on the Order Details screen (SRS UC-RC-04 step 7).</summary>
public static class OrderActions
{
    public const string PayNow = "PayNow";
    public const string Review = "Review";
    public const string EditReview = "EditReview";
    public const string SubmitComplaint = "SubmitComplaint";
    public const string ConfirmReceived = "ConfirmReceived";
    public const string RefuseDelivery = "RefuseDelivery";
}

public sealed record OrderStatusTimelineDto(
    string Status,
    DateTimeOffset Timestamp,
    string Description);
