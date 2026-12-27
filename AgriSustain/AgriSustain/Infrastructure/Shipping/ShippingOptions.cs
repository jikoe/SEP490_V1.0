namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Which carrier connection quotes fees and creates new waybills ("Shipping" section).</summary>
public sealed class ShippingOptions
{
    public const string Goship = "Goship", Ghn = "GHN";

    /// <summary>
    /// Goship (default) or GHN. Waybills made before a change keep being tracked where they were created, as long as
    /// that connection stays configured.
    /// </summary>
    public string Carrier { get; set; } = Goship;

    public bool UsesGhn => string.Equals(Carrier, Ghn, StringComparison.OrdinalIgnoreCase);
}
