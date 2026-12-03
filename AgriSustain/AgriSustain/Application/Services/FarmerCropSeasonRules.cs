using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.FarmManagement;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class FarmerCropSeasonRules(TimeProvider clock)
{
    public void ValidatePlan(CropSeason? current, SeasonPlanRequest input, Product product)
    {
        FarmState.Text(input.SeasonName, 200, "seasonName");
        FarmState.Text(input.CropVariety, 150, "cropVariety");
        FarmState.Text(input.YieldUnit, 50, "yieldUnit");
        FarmState.Amount(input.CultivatedArea, "cultivatedArea");
        FarmState.Amount(
            input.EstimatedYield,
            "estimatedYield",
            message: FarmManagementMessages.MSG93
        );
        FarmState.Require(
            input.PlantingDate != default
                && input.EstimatedHarvestDate > input.PlantingDate
                && (current is not null || input.EstimatedHarvestDate > FarmState.Today(clock)),
            FarmManagementMessages.MSG92,
            "estimatedHarvestDate"
        );
        if (input.CycleYear is { } year)
        {
            FarmState.Require(
                year is >= 1 and <= 9999 && input.PlantingDate != default
                    && input.PlantingDate.Year == year,
                FarmManagementMessages.CycleStart,
                "plantingDate"
            );
            FarmState.Require(
                input.EstimatedHarvestDate.Year == year,
                FarmManagementMessages.MSG92,
                "estimatedHarvestDate"
            );
        }
        _ = FarmState.ConvertUnit(input.EstimatedYield, input.YieldUnit, product.Unit);
        if (current is null)
            return;
        FarmState.Require(
            FarmState.Stage(current.Status) == "Planned",
            FarmManagementMessages.MSG131
        );
        if (
            current.CultivationLogs.Count > 0
            || current.HarvestBatches.Count > 0
            || current.PreOrderCampaigns.Count > 0
            || current.ContractLines.Count > 0
        )
            FarmState.Require(
                current.ProductId == input.ProductId
                    && current.FarmOrchardId == input.FarmOrchardId
                    && current.CycleYear == input.CycleYear
                    && string.IsNullOrWhiteSpace(input.NewOrchardName),
                FarmManagementMessages.MSG130,
                "productId"
            );
        if (current.HarvestBatches.Any(x => x.StockEnteredAt.HasValue))
            FarmState.Require(
                current.YieldUnit.Equals(
                    input.YieldUnit.Trim(),
                    StringComparison.OrdinalIgnoreCase
                ),
                FarmManagementMessages.Unit,
                "yieldUnit"
            );
    }

    public void ValidateStageChange(CropSeason season, string nextStage)
    {
        var perennial = season.CycleYear.HasValue;
        var expected = (FarmState.Stage(season.Status), perennial) switch
        {
            ("Planned", false) => "Planting",
            ("Planting", false) => "Growing",
            ("Growing", false) => "Harvesting",
            ("Planned", true) => "Caring",
            ("Caring", true) => "Harvesting",
            ("Harvesting", true) => "PostHarvestCare",
            _ => "",
        };
        FarmState.Require(expected != "" && expected == nextStage, FarmManagementMessages.MSG131);
        FarmState.Require(
            nextStage is not ("Planting" or "Caring")
                || season.PlantingDate <= FarmState.Today(clock),
            FarmManagementMessages.StageDate,
            "nextStage"
        );
    }

    public decimal RecordedYield(CropSeason season) =>
        season
            .HarvestBatches.Where(x => x.StockEnteredAt.HasValue && x.ActualHarvestDate.HasValue)
            .Sum(x => FarmState.ConvertUnit(x.HarvestYield, season.Product.Unit, season.YieldUnit));

    public decimal ReconcileHarvest(CropSeason season, SeasonActionRequest request, bool cancellation)
    {
        FarmState.Require(
            !FarmState.Closed(season.Status)
                && (cancellation || season.Status == "Harvesting"
                    || (season.CycleYear.HasValue && season.Status == "PostHarvestCare")),
            FarmManagementMessages.MSG131
        );
        var actual = RecordedYield(season);
        if (request.ActualYield is { } submitted)
        {
            FarmState.Require(
                cancellation ? submitted >= 0 : submitted > 0,
                FarmManagementMessages.Quantity,
                "actualYield"
            );
            FarmState.Require(
                submitted == actual,
                FarmManagementMessages.Completion,
                "actualYield"
            );
        }
        FarmState.Require(
            (cancellation ? actual >= 0 : actual > 0) && actual < 1000000000000000m,
            FarmManagementMessages.ActualHarvest,
            "actualYield"
        );
        if (!cancellation)
        {
            var latest = season.HarvestBatches.Where(x => x.StockEnteredAt.HasValue)
                .Max(x => x.ActualHarvestDate);
            FarmState.Require(
                request.CompletionDate is { } date
                    && FarmState.InSeason(season, date)
                    && date <= FarmState.Today(clock)
                    && (!latest.HasValue || date >= latest.Value),
                FarmManagementMessages.Completion,
                "completionDate"
            );
        }
        return actual;
    }

    public void ProtectCommitments(
        IReadOnlyList<FarmCommitment> commitments,
        decimal yield,
        string unit,
        DateOnly date
    )
    {
        var required = commitments.Sum(x => FarmState.ConvertUnit(x.Quantity, x.Unit, unit));
        FarmState.Require(
            yield >= required
                && !commitments.Any(x =>
                    x.Quantity > 0 && x.DeliveryDate.HasValue && date > x.DeliveryDate
                ),
            FarmManagementMessages.MSG130
        );
    }
}
