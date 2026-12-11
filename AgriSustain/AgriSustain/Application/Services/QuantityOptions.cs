namespace AgriSustain.Application.Services;

/// <summary>Selling step per unit ("Quantity" configuration section), used by the cart.</summary>
public sealed class QuantityOptions
{
    public Dictionary<string, decimal> Steps { get; set; } =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["kg"] = 1m,
            ["g"] = 1m,
            ["hộp"] = 1m,
            ["túi"] = 1m,
            ["quả"] = 1m,
            ["bó"] = 1m,
            ["lít"] = 1m,
        };
}
