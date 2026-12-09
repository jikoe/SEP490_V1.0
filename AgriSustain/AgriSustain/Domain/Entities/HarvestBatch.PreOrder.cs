namespace AgriSustain.Domain.Entities;

/// <summary>
/// UC-FAR-05 stock hold (20261206-preorder-stock-hold.sql): a batch of a season that has a pre-order campaign is
/// kept for the pre-orders, off the marketplace, until the farm opens it for ordinary sale.
/// </summary>
public partial class HarvestBatch
{
    /// <summary>Quantity kept for the pre-orders of <see cref="PreOrderCampaignId"/>; not part of AvailableQuantity.</summary>
    public decimal PreOrderHeldQuantity { get; set; }

    /// <summary>Moves every available quantity of the batch into the hold of the campaign.</summary>
    public void HoldForPreOrder(long campaignId)
    {
        PreOrderCampaignId = campaignId;
        PreOrderHeldQuantity += AvailableQuantity;
        AvailableQuantity = 0;
    }

    /// <summary>Reserves part of the hold for an allocated pre-order (counted in ReservedQuantity like a checkout).</summary>
    public void AllocateHeld(decimal quantity)
    {
        if (quantity <= 0 || quantity > PreOrderHeldQuantity)
        {
            throw new InvalidOperationException("The pre-order hold cannot satisfy this allocation.");
        }
        PreOrderHeldQuantity -= quantity;
        ReservedQuantity += quantity;
    }

    /// <summary>Opens what is left of the hold for ordinary sale and returns that quantity.</summary>
    public decimal ReleasePreOrderHold()
    {
        var released = PreOrderHeldQuantity;
        AvailableQuantity += released;
        PreOrderHeldQuantity = 0;
        return released;
    }
}
