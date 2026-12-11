using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.FarmManagement;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class FarmerHarvestBatchRules(TimeProvider clock)
{
    public void ValidateHarvest(CropSeason season, Product product, HarvestBatchRequest input)
    {
        Identity(season, product, input);
        FarmState.Require(
            season.CycleYear.HasValue
                ? season.Status == "Harvesting"
                : FarmState.ActiveSeason(season.Status),
            season.CycleYear.HasValue
                ? FarmManagementMessages.HarvestStage
                : FarmManagementMessages.MSG131,
            "cropSeasonId"
        );
        FarmState.Require(
            input.ActualHarvestDate is { } date
                && FarmState.InSeason(season, date)
                && date <= FarmState.Today(clock),
            FarmManagementMessages.DateRange,
            "actualHarvestDate"
        );
        FarmState.Require(
            input.ExpirationDate.HasValue && input.ExpirationDate > input.ActualHarvestDate,
            FarmManagementMessages.MSG102,
            "expirationDate"
        );
        FarmState.Amount(input.ActualYield, "actualYield", message: FarmManagementMessages.MSG103);
    }

    private static void Identity(CropSeason season, Product product, HarvestBatchRequest input)
    {
        FarmState.Text(input.Unit, 50, "unit");
        FarmState.Text(input.BatchCode, 100, "batchCode");
        FarmState.Require(
            input.BatchCode.Trim().All(c => c is >= '!' and <= '~'),
            FarmManagementMessages.MSG120,
            "batchCode"
        );
        FarmState.Require(
            season.ProductId == product.ProductId
                && season.FarmerProfileId == product.FarmerProfileId,
            FarmManagementMessages.ProductSeason,
            "cropSeasonId"
        );
        FarmState.Require(
            string.Equals(product.Unit, input.Unit.Trim(), StringComparison.OrdinalIgnoreCase),
            FarmManagementMessages.MSG103,
            "unit"
        );
    }

    public (decimal Adjustment, decimal Held, decimal Shipped) Balance(HarvestBatch batch)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        decimal adjustment = batch
            .InventoryMovements.Where(x => x.MovementType == "Adjustment")
            .Sum(x => x.QuantityChange);
        decimal held =
            batch.OrderItemBatchAllocations.Count > 0
                ? batch
                    .OrderItemBatchAllocations.Where(x =>
                        (x.AllocationStatus is "Reserved" or "Held" or "Active")
                        && (!x.ExpiresAt.HasValue || x.ExpiresAt > now)
                    )
                    .Sum(x => x.AllocatedQuantity)
                : batch.ReservedQuantity;
        // Stock movements are in the batch unit; contract shipments may use another unit.
        // Prefer a linked dispatch ledger entry, retaining the old fallback for unposted shipments.
        decimal shipped = Math.Max(
            batch.OrderItemBatchAllocations.Sum(allocation =>
                batch.InventoryMovements.Any(m =>
                    m.OrderItemBatchAllocationId == allocation.OrderItemBatchAllocationId
                    && (m.MovementType is "Dispatch" or "StockOut")
                )
                    ? -batch
                        .InventoryMovements.Where(m =>
                            m.OrderItemBatchAllocationId == allocation.OrderItemBatchAllocationId
                            && (m.MovementType is "Dispatch" or "StockOut")
                        )
                        .Sum(m => m.QuantityChange)
                    : allocation.ShipmentItems.Sum(x => x.ShippedQuantity)
            ),
            -batch
                .InventoryMovements.Where(x => x.MovementType is "Dispatch" or "StockOut")
                .Sum(x => x.QuantityChange)
        );
        return (adjustment, held, shipped);
    }

    public void ReconcileStock(HarvestBatch batch, decimal adjustment = 0)
    {
        var b = Balance(batch);
        FarmState.Require(
            batch.HarvestYield + b.Adjustment + adjustment - b.Held - b.Shipped
                - batch.PreOrderHeldQuantity >= 0,
            adjustment == 0 ? FarmManagementMessages.MSG103 : FarmManagementMessages.BatchAdjustmentBalance,
            "quantity"
        );
    }

    public void ProtectCommitments(IReadOnlyList<FarmCommitment> commitments, DateOnly expiry) =>
        FarmState.Require(
            !commitments.Any(x =>
                x.Quantity > 0 && x.DeliveryDate.HasValue && expiry <= x.DeliveryDate
            ),
            FarmManagementMessages.MSG130,
            "expirationDate"
        );

    public bool IsEligible(HarvestBatch batch) =>
        batch.StockEnteredAt.HasValue
        && batch.ActualHarvestDate is { } date
        && FarmState.InSeason(batch.CropSeason, date)
        && batch.ActualHarvestDate <= FarmState.Today(clock)
        && batch.ExpirationDate > FarmState.Today(clock)
        && batch.Status is not ("Blocked" or "Recalled" or "Expired" or "Suspect" or "Planned")
        && batch.TraceabilityQrcode?.IsRevoked != true;

    public void ValidateQrEligibility(HarvestBatch batch)
    {
        FarmState.Require(
            batch.StockEnteredAt.HasValue
                && batch.ActualHarvestDate.HasValue
                && batch.ActualHarvestDate <= FarmState.Today(clock)
                && batch.CropSeason.CultivationLogs.Count > 0,
            FarmManagementMessages.MSG136
        );
        FarmState.Require(IsEligible(batch), FarmManagementMessages.MSG139);
    }
}
