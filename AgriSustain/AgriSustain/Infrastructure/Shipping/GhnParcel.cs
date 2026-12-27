using AgriSustain.Application.Interfaces;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>What a fee quote and a waybill have in common, so both are priced alike.</summary>
internal static class GhnParcel
{
    /// <summary>GHN insures at most 5 million VND per order.</summary>
    private const long MaxInsuranceValue = 5_000_000;

    private const int HeavyFromGrams = 20_000;

    /// <summary>GHN payer value: 1 = shop pays (the customer already paid the delivery fee at checkout).</summary>
    private const int ShopPays = 1;

    /// <summary>2 = parcel under 20 kg, 5 = heavy goods.</summary>
    public static int ServiceType(int grams) => grams < HeavyFromGrams ? 2 : 5;

    public static long Insurance(decimal declaredValue) =>
        decimal.ToInt64(Math.Clamp(decimal.Ceiling(declaredValue), 0, MaxInsuranceValue));

    public static IReadOnlyList<GhnItem> Items(int grams, GoshipOptions size) =>
        [new("Nông sản", 1, grams, size.ParcelLength, size.ParcelWidth, size.ParcelHeight)];

    public static GhnOrderRequest Order(string? orderCode, string? note, ShipmentParty sender, GhnAddress from,
        ShipmentParty recipient, GhnAddress to, int grams, decimal declaredValue, GoshipOptions size) => new(
        ShopPays,
        "CHOXEMHANGKHONGTHU",
        note,
        orderCode,
        sender.Name, sender.Phone, sender.Street, from.Ward!, from.District, from.Province,
        // Returned goods go back to the farm, not to the platform's GHN shop.
        sender.Name, sender.Phone, sender.Street, from.Ward!, from.District, from.Province,
        recipient.Name, recipient.Phone, recipient.Street, to.Ward!, to.District, to.Province,
        0,
        Insurance(declaredValue),
        ServiceType(grams),
        grams, size.ParcelLength, size.ParcelWidth, size.ParcelHeight,
        Items(grams, size));
}
