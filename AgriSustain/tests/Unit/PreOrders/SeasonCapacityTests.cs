using AgriSustain.Application.Services;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;
using Xunit;

namespace AgriSustain.UnitTests.PreOrders;

/// <summary>BR-CAP-01 season capacity shared by pre-orders and offtake contracts (acceptance cases 1–10).</summary>
public sealed class SeasonCapacityTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static CropSeason Season(decimal tonnes = 10m) => new()
    {
        CropSeasonId = 1, EstimatedYield = tonnes, YieldUnit = "tấn", Product = new Product { Unit = "kg" }
    };

    private static PreOrderCampaign Campaign(long id, string status, decimal targetKg, decimal committedKg,
        params PreOrderReservation[] reservations)
    {
        var campaign = new PreOrderCampaign
        {
            PreOrderCampaignId = id, CropSeasonId = 1, Status = status, TargetYield = targetKg,
            CommittedYield = committedKg, Product = new Product { Unit = "kg" }
        };
        foreach (var reservation in reservations)
        {
            campaign.PreOrderReservations.Add(reservation);
        }
        return campaign;
    }

    private static PreOrderReservation Reserved(decimal kg, DateTime expiresAt) => new()
    {
        Quantity = kg, ReservationStatus = PreOrderRules.Reserved, ExpiresAt = expiresAt
    };

    private static ContractLine Contract(string status, decimal committedTonnes, decimal deliveredTonnes = 0)
    {
        var line = new ContractLine
        {
            CommittedQuantity = committedTonnes, UnitSnapshot = "tấn", B2bcontract = new B2bcontract { Status = status }
        };
        line.ContractMilestones.Add(new ContractMilestone { DeliveredQuantity = deliveredTonnes });
        return line;
    }

    private static decimal ForCustomers(CropSeason season, ContractLine[] lines, PreOrderCampaign[] campaigns,
        PreOrderCampaign campaign)
    {
        var seasonKg = SeasonCapacity.CampaignAvailable(season, lines, campaigns, campaign, Now)!.Value * 1000m;
        return Math.Min(PreOrderRules.Remaining(campaign, Now), seasonKg);
    }

    [Fact(DisplayName = "[BR-CAP-01] An Active campaign holds its whole target against new commitments")]
    public void ActiveCampaign_HoldsTarget()
    {
        var campaign = Campaign(1, PreOrderRules.Active, 6000m, 1000m);
        var season = Season();

        Assert.Equal(4m, SeasonCapacity.NewCommitments(season, [], [campaign], null, Now));
        Assert.Equal(5000m, ForCustomers(season, [], [campaign], campaign));
    }

    [Fact(DisplayName = "[BR-CAP-01] Customers still order inside the campaign's share when nothing is left for new commitments")]
    public void SeasonFull_CustomersUseCampaignShare()
    {
        var campaign = Campaign(1, PreOrderRules.Active, 6000m, 1000m);
        var season = Season();
        ContractLine[] lines = [Contract("Active", 4m)];

        Assert.Equal(0m, SeasonCapacity.NewCommitments(season, lines, [campaign], null, Now));
        Assert.Equal(5000m, ForCustomers(season, lines, [campaign], campaign));
    }

    [Fact(DisplayName = "[BR-CAP-01] A Closed campaign releases its unsold target")]
    public void ClosedCampaign_ReleasesUnsoldTarget()
    {
        var campaign = Campaign(1, PreOrderRules.Closed, 6000m, 1000m);

        Assert.Equal(9m, SeasonCapacity.NewCommitments(Season(), [], [campaign], null, Now));
    }

    [Fact(DisplayName = "[BR-CAP-01] An expired reservation of an Active campaign frees campaign room, not new capacity")]
    public void ExpiredReservation_ActiveCampaign()
    {
        var expired = Campaign(1, PreOrderRules.Active, 6000m, 1000m, Reserved(2000m, Now.AddMinutes(-1)));
        var live = Campaign(1, PreOrderRules.Active, 6000m, 1000m, Reserved(2000m, Now.AddMinutes(10)));
        var season = Season();

        Assert.Equal(4m, SeasonCapacity.NewCommitments(season, [], [expired], null, Now));
        Assert.Equal(4m, SeasonCapacity.NewCommitments(season, [], [live], null, Now));
        Assert.Equal(5000m, ForCustomers(season, [], [expired], expired));
        Assert.Equal(3000m, ForCustomers(season, [], [live], live));
    }

    [Fact(DisplayName = "[BR-CAP-01] An expired reservation of a Closed campaign is released to the season")]
    public void ExpiredReservation_ClosedCampaign()
    {
        var expired = Campaign(1, PreOrderRules.Closed, 6000m, 1000m, Reserved(2000m, Now.AddMinutes(-1)));
        var live = Campaign(1, PreOrderRules.Closed, 6000m, 1000m, Reserved(2000m, Now.AddMinutes(10)));

        Assert.Equal(9m, SeasonCapacity.NewCommitments(Season(), [], [expired], null, Now));
        Assert.Equal(7m, SeasonCapacity.NewCommitments(Season(), [], [live], null, Now));
    }

    [Fact(DisplayName = "[BR-CAP-01] A cancelled campaign keeps only the allocations still in effect")]
    public void CancelledCampaign_KeepsAllocationsInEffect()
    {
        // Committed already excludes allocated pre-orders that were cancelled and returned to stock.
        var cancelled = Campaign(1, PreOrderRules.Cancelled, 6000m, 2000m);
        var draft = Campaign(2, PreOrderRules.Draft, 3000m, 0m);

        Assert.Equal(8m, SeasonCapacity.NewCommitments(Season(), [], [cancelled, draft], null, Now));
    }

    [Theory(DisplayName = "[BR-CAP-01] Completed and Terminated contracts hold what was delivered")]
    [InlineData("Completed", 7)]
    [InlineData("Terminated", 7)]
    [InlineData("Active", 6)]
    [InlineData("AwaitingDeposit", 6)]
    public void Contracts_HoldCommittedOrDelivered(string status, decimal expected)
    {
        ContractLine[] lines = [Contract(status, 4m, 3m)];

        Assert.Equal(expected, SeasonCapacity.NewCommitments(Season(), lines, [], null, Now));
    }

    [Fact(DisplayName = "[BR-CAP-01] Other campaigns of the season hold their own share")]
    public void OtherCampaigns_HoldTheirShare()
    {
        var mine = Campaign(1, PreOrderRules.Active, 6000m, 0m);
        var other = Campaign(2, PreOrderRules.Active, 7000m, 0m);
        var season = Season();

        Assert.Equal(3000m, ForCustomers(season, [], [mine, other], mine));
        Assert.Equal(4m, SeasonCapacity.NewCommitments(season, [], [mine, other], 2, Now));
    }

    [Fact(DisplayName = "[BR-CAP-01] A unit that cannot be converted gives no capacity")]
    public void UnknownUnit_GivesNull()
    {
        var line = Contract("Active", 1m);
        line.UnitSnapshot = "thùng";

        Assert.Null(SeasonCapacity.NewCommitments(Season(), [line], [], null, Now));
    }
}
