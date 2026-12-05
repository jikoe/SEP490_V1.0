namespace AgriSustain.Application.DTOs.Checkout;

/// <summary>
/// A priced checkout summary. <see cref="MaxPoints"/> is the most reward points this order accepts
/// (BR-RP-01..03: balance and the discount cap after the voucher); null when no point policy is configured.
/// It is informative only and is not compared when the order is placed.
/// </summary>
public sealed record CheckoutQuoteDto(Guid Id, CheckoutRequest Input,
    IReadOnlyList<CheckoutLine> Lines, decimal Subtotal, decimal DeliveryFee,
    decimal VoucherDiscount, decimal PointsDiscount, decimal Total, DateTimeOffset ExpiresAt,
    DateTimeOffset ExpectedDeliveryAt, long? VoucherId, long? VoucherFarmerId, string? Warning,
    IReadOnlyDictionary<long, decimal>? SellerDeliveryFees = null, long? MaxPoints = null);
