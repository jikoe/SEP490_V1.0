namespace AgriSustain.Application.DTOs.Orders;

public sealed record SellerOrderQuery(
    string? Keyword = null,
    string? Status = null,
    string? OrderType = null,
    string? PaymentStatus = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    int Page = 1,
    int PageSize = 10
);

public sealed record OrderActionRequest(
    string Version,
    string RequestKey,
    string? Reason = null,
    string? Explanation = null,
    string[]? EvidenceUrls = null,
    long? EvidenceRequestId = null
);

public sealed record OrderLineResponse(
    long OrderItemId,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Subtotal,
    string? ImageUrl,
    IReadOnlyList<AllocationResponse> Allocations
);

public sealed record AllocationResponse(
    string BatchCode,
    DateOnly? ExpirationDate,
    decimal AllocatedQuantity,
    string Status,
    string BatchStatus
);

public sealed record TimelineResponse(
    string? OldStatus,
    string NewStatus,
    DateTime OccurredAt,
    string? Reason
);

public sealed record ShipmentResponse(
    long ShipmentId,
    string Status,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    DateTime? ReceivedAt,
    string? TrackingNumber = null
);

public sealed record EvidenceRequestResponse(
    long EvidenceRequestId,
    DateTime RequestedAt,
    DateTime? DueAt,
    string Status,
    DateTime? RespondedAt,
    string? Instructions
);

public sealed record ComplaintResponse(
    long DisputeTicketId,
    string Reason,
    string? Description,
    string Status,
    decimal? RefundAmount,
    string? ResolutionNotes,
    IReadOnlyList<EvidenceRequestResponse> EvidenceRequests
);

public sealed record SellerOrderResponse(
    long SellerOrderId,
    string SellerOrderCode,
    long OrderId,
    string OrderCode,
    string OrderType,
    DateTime OrderDate,
    string Status,
    string ParentStatus,
    string RecipientName,
    string RecipientPhone,
    string ShippingAddress,
    string? Notes,
    decimal Subtotal,
    decimal DiscountShare,
    decimal DeliveryFee,
    decimal FinalAmount,
    string PaymentStatus,
    decimal VerifiedPayment,
    decimal RequiredPayment,
    DateTime? DeliveredAt,
    DateTime? ComplaintDeadline,
    DateTime? ReceivedAt,
    string Version,
    bool CanConfirm,
    bool CanMarkReady,
    bool CanDispatch,
    bool CanReject,
    IReadOnlyList<OrderLineResponse> Items,
    IReadOnlyList<ShipmentResponse> Shipments,
    IReadOnlyList<TimelineResponse> Timeline,
    IReadOnlyList<ComplaintResponse> Complaints,
    string? VoucherCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? BankName = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? BankAccount = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? BankAccountName = null,
    bool IsRefunded = false,
    decimal RefundableAmount = 0,
    decimal RefundedAmount = 0,
    bool NotificationPending = false,
    string? PaymentMethod = null,
    string? CancelRequestStatus = null,
    string? CancelRequestReason = null,
    DateTime? ConfirmDeadline = null,
    DateTime? DispatchDeadline = null,
    DateTime? CancelResponseDeadline = null
);

public sealed record PackingSlipResponse(
    long SellerOrderId,
    string SellerOrderCode,
    string MasterOrderCode,
    string RecipientName,
    string RecipientPhone,
    string ShippingAddress,
    DateTime OrderDate,
    string? Notes,
    IReadOnlyList<PackingSlipItemResponse> Items,
    decimal Subtotal,
    decimal DeliveryFee,
    string? VoucherCode,
    decimal DiscountShare,
    decimal FinalAmount
);

public sealed record PackingSlipItemResponse(
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineAmount,
    string? BatchCode,
    DateOnly? ExpirationDate = null
);

/// <summary>UC-RC-04: customer cancels a farm part (or the unpaid order) or asks the farm to cancel it.</summary>
public sealed record BuyerCancelRequest(string? Reason, string? RequestKey);

/// <summary>Outcome of a customer cancel: Cancelled (with any refund requested) or Requested (waiting for the farm).</summary>
public sealed record BuyerCancelResult(string Outcome, string Message, decimal RefundAmount);

/// <summary>UC-FAR-06: the farm approves or declines a customer cancel request.</summary>
public sealed record CancelRequestDecision(bool Approve, string? Note, string? RequestKey);
