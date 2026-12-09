using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// BR-PRE-02 season capacity, in the season's yield unit. Uses the same offtake rule as
/// <see cref="OfftakeContractRules.RemainingSeasonCapacity"/>: completed and terminated contracts count delivered quantity.
/// </summary>
public static class PreOrderCapacity
{
    /// <summary>Quantity committed to offtake contracts; null when a unit cannot be converted.</summary>
    public static decimal? Offtake(CropSeason season, IEnumerable<ContractLine> lines)
    {
        decimal total = 0;
        foreach (var line in lines)
        {
            var quantity = line.B2bcontract.Status is "Completed" or "Terminated"
                ? line.ContractMilestones.Sum(m => m.DeliveredQuantity) : line.CommittedQuantity;
            if (!OfftakeContractRules.TryConvertQuantity(quantity, line.UnitSnapshot, season.YieldUnit, out var converted))
            {
                return null;
            }
            total += converted;
        }
        return total;
    }

    /// <summary>
    /// Quantity used by the season's campaigns other than <paramref name="exceptCampaignId"/>: committed plus held;
    /// with <paramref name="reserveOpenTargets"/>, an Upcoming or Active campaign counts at least its whole target.
    /// Draft and Cancelled campaigns use nothing. Null when a unit cannot be converted.
    /// </summary>
    public static decimal? Campaigns(CropSeason season, IEnumerable<PreOrderCampaign> campaigns, long? exceptCampaignId,
        bool reserveOpenTargets, DateTime nowUtc)
    {
        decimal total = 0;
        foreach (var campaign in campaigns.Where(x => x.PreOrderCampaignId != (exceptCampaignId ?? 0)
                     && x.Status is not (PreOrderRules.Draft or PreOrderRules.Cancelled)))
        {
            var used = campaign.CommittedYield + PreOrderRules.Held(campaign, nowUtc);
            if (reserveOpenTargets && campaign.Status is PreOrderRules.Upcoming or PreOrderRules.Active)
            {
                used = Math.Max(used, campaign.TargetYield);
            }
            var unit = campaign.Product?.Unit ?? season.Product?.Unit ?? season.YieldUnit;
            if (!OfftakeContractRules.TryConvertQuantity(used, unit, season.YieldUnit, out var converted))
            {
                return null;
            }
            total += converted;
        }
        return total;
    }

    /// <summary>Estimated yield − offtake − campaigns, never below 0; null when a unit cannot be converted.</summary>
    public static decimal? SeasonRemaining(CropSeason season, IEnumerable<ContractLine> lines,
        IEnumerable<PreOrderCampaign> campaigns, long? exceptCampaignId, bool reserveOpenTargets, DateTime nowUtc)
    {
        var offtake = Offtake(season, lines);
        var used = Campaigns(season, campaigns, exceptCampaignId, reserveOpenTargets, nowUtc);
        return offtake is null || used is null ? null : Math.Max(0, season.EstimatedYield - offtake.Value - used.Value);
    }
}
