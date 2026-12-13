using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// UC-FAR-05 stock hold: a harvest batch recorded (UC-FAR-04) for a crop season whose pre-order campaign still holds
/// stock is kept for the pre-orders and shown out of stock on the marketplace; the Farmer opens what is left for
/// ordinary sale after serving the pre-orders, or it opens by itself when the campaign is cancelled or completed.
/// </summary>
public sealed class PreOrderStockHold(IPreOrderRepository repository)
{
    /// <summary>Holds the new batch when its season has a campaign that holds stock. Returns the campaign, if any.</summary>
    public async Task<PreOrderCampaign?> HoldAsync(HarvestBatch batch, CancellationToken cancellationToken)
    {
        if (batch.AvailableQuantity <= 0)
        {
            return null;
        }
        var campaign = await repository.StockHoldCampaignAsync(batch.ProductId, batch.CropSeasonId,
            cancellationToken);
        if (campaign is null || !PreOrderRules.HoldsStock(campaign))
        {
            return null;
        }
        batch.HoldForPreOrder(campaign.PreOrderCampaignId);
        return campaign;
    }

    /// <summary>
    /// Like <see cref="HoldAsync"/>, but a batch that would not arrive with enough shelf life even if shipped today
    /// (BR-PRE-09) is not kept: it stays on ordinary sale. Returns the campaign of the season and whether it was kept.
    /// </summary>
    public async Task<(PreOrderCampaign? Campaign, bool Held)> TryHoldAsync(HarvestBatch batch, DateOnly today,
        CancellationToken cancellationToken)
    {
        if (batch.AvailableQuantity <= 0)
        {
            return (null, false);
        }
        var campaign = await repository.StockHoldCampaignAsync(batch.ProductId, batch.CropSeasonId,
            cancellationToken);
        if (campaign is null || !PreOrderRules.HoldsStock(campaign))
        {
            return (null, false);
        }
        if (!PreOrderRules.FreshEnough(batch, today))
        {
            return (campaign, false);
        }
        batch.HoldForPreOrder(campaign.PreOrderCampaignId);
        return (campaign, true);
    }

    /// <summary>Opens every quantity still kept for the campaign and marks it released. Returns that quantity.</summary>
    public static async Task<decimal> ReleaseAsync(IPreOrderRepository repository, PreOrderCampaign campaign,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var released = 0m;
        foreach (var batch in await repository.HeldBatchesAsync(campaign.PreOrderCampaignId, cancellationToken))
        {
            released += batch.ReleasePreOrderHold();
        }
        campaign.StockReleasedAt ??= nowUtc;
        return released;
    }
}
