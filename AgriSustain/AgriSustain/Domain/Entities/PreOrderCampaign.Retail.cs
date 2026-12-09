namespace AgriSustain.Domain.Entities;

/// <summary>
/// Retail pre-order terms (Infrastructure/Data/20261204-retail-preorder.sql). StartDate is the first selling day and
/// EndDate the order cut-off day, both Vietnam calendar dates stored at midnight.
/// </summary>
public partial class PreOrderCampaign
{
    public DateOnly? DeliveryFrom { get; set; }

    public DateOnly? DeliveryTo { get; set; }

    public decimal? MaxPerCustomer { get; set; }

    public DateTime? RescheduledAt { get; set; }

    public string? RescheduleReason { get; set; }

    public string? CancelReason { get; set; }

    public DateTime? CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    /// <summary>When the farm opened the held harvest for ordinary sale (20261206-preorder-stock-hold.sql); null while
    /// the season's batches are still kept for the pre-orders.</summary>
    public DateTime? StockReleasedAt { get; set; }
}
