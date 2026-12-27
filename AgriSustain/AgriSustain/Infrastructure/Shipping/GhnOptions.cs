namespace AgriSustain.Infrastructure.Shipping;

/// <summary>
/// Giao Hàng Nhanh connection. The parcel size and estimated days are the ones of <see cref="GoshipOptions"/>, and
/// so is the address catalogue; its fallback pickup addresses are not used.
/// </summary>
public sealed class GhnOptions
{
    /// <summary>
    /// Test: https://dev-online-gateway.ghn.vn/shiip/public-api/, production: https://online-gateway.ghn.vn/shiip/public-api/
    /// (production sends real shippers).
    /// </summary>
    public string BaseUrl { get; set; } = "https://dev-online-gateway.ghn.vn/shiip/public-api/";

    /// <summary>API token of the GHN account; configure through a secret store.</summary>
    public string? Token { get; set; }

    public int ShopId { get; set; }

    /// <summary>Public tracking page; the waybill code is appended.</summary>
    public string TrackingUrl { get; set; } = "https://tracking.ghn.dev/?order_code=";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Token) && ShopId > 0;
}
