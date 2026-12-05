namespace AgriSustain.Application.DTOs.Checkout;

public sealed record CheckoutContextDto(IReadOnlyList<CheckoutLine> SelectedItems,
    IReadOnlyList<CheckoutAddress> Addresses, long AvailablePoints,
    IReadOnlyList<VoucherOption> Vouchers);

/// <summary>
/// A voucher the buyer can pick on checkout. <see cref="Eligible"/> is a preview against the
/// selected items; the quote still validates the code on the server.
/// <see cref="IneligibleReason"/> says why it cannot be picked: <see cref="VoucherIneligibleReasons.UsageLimit"/>
/// (the customer has used all their uses) or <see cref="VoucherIneligibleReasons.MinOrder"/> (the base is below the
/// minimum order amount); null when eligible.
/// </summary>
public sealed record VoucherOption(string Code, string DiscountType, decimal DiscountValue,
    decimal? MaxDiscountAmount, decimal MinOrderAmount, DateTime EndDate,
    long? FarmerProfileId, string? FarmName, bool Eligible, string? IneligibleReason = null);

/// <summary>Reasons a voucher cannot be picked on checkout (<see cref="VoucherOption.IneligibleReason"/>).</summary>
public static class VoucherIneligibleReasons
{
    /// <summary>GBR-17 / BR-PV-03: the customer has no use left on this voucher.</summary>
    public const string UsageLimit = "USAGE_LIMIT";

    /// <summary>GBR-17: the item subtotal the voucher applies to is below its minimum order amount.</summary>
    public const string MinOrder = "MIN_ORDER";
}
