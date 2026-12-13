using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

/// <summary>
/// BR-CAP-01 Season capacity, shared by retail pre-orders and offtake contracts. Every quantity is converted to the
/// season's yield unit; a result is null when a unit cannot be converted.
/// <list type="bullet">
/// <item>An offtake contract holds its committed quantity; a Completed or Terminated one holds what was delivered.
/// Which contracts count (draft, unconfirmed, rejected, expired...) is decided by the caller's query.</item>
/// <item>A Draft campaign holds nothing. An Upcoming or Active campaign holds the larger of its target and
/// committed + unexpired held quantity. Any other campaign (Closed, Fulfilling, Completed, Cancelled) holds its
/// committed + unexpired held quantity: committed already drops when an allocated pre-order is cancelled and its
/// quantity returns to stock, so only allocations still in effect stay counted.</item>
/// </list>
/// Two figures come out: <see cref="NewCommitments"/> for a new offtake commitment or a new/larger campaign target,
/// and <see cref="CampaignAvailable"/> for a retail customer ordering inside one campaign.
/// </summary>
public static class SeasonCapacity
{
    /// <summary>Quantity held by the given offtake contract lines.</summary>
    public static decimal? Offtake(CropSeason season, IEnumerable<ContractLine> lines)
    {
        decimal total = 0;
        foreach (var line in lines)
        {
            var quantity = line.B2bcontract.Status is "Terminated" or "Completed"
                ? line.ContractMilestones.Sum(m => m.DeliveredQuantity)
                : line.CommittedQuantity;
            if (!OfftakeContractRules.TryConvertQuantity(quantity, line.UnitSnapshot, season.YieldUnit,
                    out var converted))
            {
                return null;
            }
            total += converted;
        }
        return total;
    }

    /// <summary>Quantity one campaign holds of its season.</summary>
    public static decimal? Campaign(CropSeason season, PreOrderCampaign campaign, DateTime nowUtc)
    {
        if (campaign.Status == PreOrderRules.Draft)
        {
            return 0;
        }
        var used = campaign.CommittedYield + PreOrderRules.Held(campaign, nowUtc);
        if (campaign.Status is PreOrderRules.Upcoming or PreOrderRules.Active)
        {
            used = Math.Max(used, campaign.TargetYield);
        }
        var unit = campaign.Product?.Unit ?? season.Product?.Unit ?? season.YieldUnit;
        return OfftakeContractRules.TryConvertQuantity(used, unit, season.YieldUnit, out var converted)
            ? converted : null;
    }

    /// <summary>Quantity held by the season's campaigns, except <paramref name="exceptCampaignId"/>.</summary>
    public static decimal? Campaigns(CropSeason season, IEnumerable<PreOrderCampaign> campaigns,
        long? exceptCampaignId, DateTime nowUtc)
    {
        decimal total = 0;
        foreach (var campaign in campaigns.Where(x => x.PreOrderCampaignId != (exceptCampaignId ?? 0)))
        {
            var held = Campaign(season, campaign, nowUtc);
            if (held is null)
            {
                return null;
            }
            total += held.Value;
        }
        return total;
    }

    /// <summary>
    /// Capacity left for a new commitment: estimated yield − offtake − campaigns (except
    /// <paramref name="exceptCampaignId"/>, the campaign being edited), never below 0.
    /// </summary>
    public static decimal? NewCommitments(CropSeason season, IEnumerable<ContractLine> lines,
        IEnumerable<PreOrderCampaign> campaigns, long? exceptCampaignId, DateTime nowUtc)
    {
        var offtake = Offtake(season, lines);
        var used = Campaigns(season, campaigns, exceptCampaignId, nowUtc);
        return offtake is null || used is null
            ? null
            : Math.Max(0, season.EstimatedYield - offtake.Value - used.Value);
    }

    /// <summary>
    /// What retail customers can still order inside <paramref name="campaign"/>, in the season's unit: the season
    /// capacity after offtake and the other campaigns, minus this campaign's committed + unexpired held quantity.
    /// The part of the season reserved for this campaign belongs to it, so this can be above
    /// <see cref="NewCommitments"/>. The caller also caps it by the campaign's own remaining target.
    /// </summary>
    public static decimal? CampaignAvailable(CropSeason season, IEnumerable<ContractLine> lines,
        IEnumerable<PreOrderCampaign> campaigns, PreOrderCampaign campaign, DateTime nowUtc)
    {
        var offtake = Offtake(season, lines);
        var others = Campaigns(season, campaigns, campaign.PreOrderCampaignId, nowUtc);
        var unit = campaign.Product?.Unit ?? season.Product?.Unit ?? season.YieldUnit;
        if (offtake is null || others is null
            || !OfftakeContractRules.TryConvertQuantity(
                campaign.CommittedYield + PreOrderRules.Held(campaign, nowUtc), unit, season.YieldUnit, out var own))
        {
            return null;
        }
        return Math.Max(0, season.EstimatedYield - offtake.Value - others.Value - own);
    }
}
