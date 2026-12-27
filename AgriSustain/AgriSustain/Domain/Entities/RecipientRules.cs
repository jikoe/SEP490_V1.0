using System.Text.RegularExpressions;

namespace AgriSustain.Domain.Entities;

/// <summary>What can be checked of a typed street address, and when the recipient of an order may be corrected.</summary>
public static partial class RecipientRules
{
    public const string VagueDetail =
        "Địa chỉ quá sơ sài. Vui lòng ghi số nhà và tên đường, hoặc thôn, xóm, ấp (ví dụ: 12 Nguyễn Trãi, Thôn 3).";

    /// <summary>
    /// False for text no courier can use: "abc", "12345", "...", "aaaa". A house number is not required, because many
    /// rural addresses have none. Whether the house exists cannot be known here.
    /// </summary>
    public static bool IsUsableDetail(string? detail)
    {
        string text = detail?.Trim() ?? "";
        int words = Word().Count(text);
        return words > 0 && (words > 1 || text.Any(char.IsDigit)) && !Repeated().IsMatch(text);
    }

    /// <summary>
    /// The customer may correct the name, phone and street while a parcel is still to be delivered. Once one farm's
    /// parcel arrived, the address is known to be right and stays as the record of that delivery.
    /// </summary>
    public static bool CanEdit(Order order) => order.OrderType is "Retail" or "PreOrder" && NothingDelivered(order);

    /// <summary>Same limit for Customer Support, who may also correct a wholesale order.</summary>
    public static bool NothingDelivered(Order order)
    {
        var open = order.SellerOrders.Where(part => part.Status is not ("Cancelled" or "Rejected")).ToList();
        return order.OrderStatus != "Cancelled"
            && open.Count > 0
            && open.All(part => part.B2bcontractId is null && IsUndelivered(part.Status));
    }

    /// <summary>The goods left the farm, so the carrier has its own copy of the recipient.</summary>
    public static bool IsWithCarrier(string status) => status is "Shipping" or "InTransit" or "DeliveryFailed";

    private static bool IsUndelivered(string status) => IsWithCarrier(status)
        || status is "PendingPayment" or "Pending" or "Confirmed" or "Preparing" or "ReadyToShip" or "Ready";

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"(\p{L})\1{3}", RegexOptions.IgnoreCase)]
    private static partial Regex Repeated();
}
