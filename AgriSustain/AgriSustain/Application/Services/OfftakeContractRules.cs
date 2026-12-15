using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Application.Services.PreOrders;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class OfftakeContractRules
{
    public const string AmendmentHeading = "\n\nĐề xuất sửa đổi:\n";
    public const string DepositTitle = "Đặt cọc";
    public const string ShortageSettledAction = "ShortageSettled";
    public const string OverdueInvoiceSupportAction = "OverdueInvoiceSupportRequest";
    public static readonly TimeSpan InspectionWindow = TimeSpan.FromHours(48);
    public static readonly TimeSpan ProposalResponseWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan InvoiceOverdueReminderWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan AccountConfirmationReminderWindow = TimeSpan.FromHours(72);
    public const int FinanceRefundSlaWorkingDays = 3;

    public static DateTime InspectionDeadline(DateTime shippedAt) =>
        DateTime.SpecifyKind(shippedAt, DateTimeKind.Utc).Add(InspectionWindow);

    public static DateTime ProposalResponseDeadline(DateTime submittedAt) =>
        DateTime.SpecifyKind(submittedAt, DateTimeKind.Utc).Add(ProposalResponseWindow);

    /// <summary>End of the Nth Vietnam working day (skipping Saturday and Sunday) after startUtc.</summary>
    public static DateTime AddWorkingDaysEndUtc(DateTime startUtc, int workingDays)
    {
        var day = DateOnly.FromDateTime(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc).AddHours(7));
        int remaining = workingDays;
        while (remaining > 0)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                remaining--;
        }
        return day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
    }

    public static DateTime FinalInvoiceDeadline(DateTime issuedAt, DateOnly deliveryDate)
    {
        var minimum = DateTime.SpecifyKind(issuedAt, DateTimeKind.Utc).AddHours(24);
        var agreed = deliveryDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        return minimum > agreed ? minimum : agreed;
    }

    // Older invoices stored the milestone's date at midnight without a time zone.
    public static DateTime EffectiveInvoiceDeadline(Invoice invoice, DateOnly? deliveryDate)
    {
        var minimum = DateTime.SpecifyKind(invoice.IssuedAt, DateTimeKind.Utc).AddHours(24);
        if (invoice.DueAt is not DateTime due)
            return deliveryDate.HasValue ? FinalInvoiceDeadline(invoice.IssuedAt, deliveryDate.Value) : minimum;
        if (due.TimeOfDay == TimeSpan.Zero && deliveryDate == DateOnly.FromDateTime(due))
            return FinalInvoiceDeadline(invoice.IssuedAt, deliveryDate.Value);
        var dueUtc = DateTime.SpecifyKind(due, DateTimeKind.Utc);
        return dueUtc > minimum ? dueUtc : minimum;
    }

    public static string FormatVietnamDeadline(DateTime utcDeadline)
    {
        var local = DateTime.SpecifyKind(utcDeadline, DateTimeKind.Utc).AddHours(7);
        if (local.TimeOfDay == TimeSpan.Zero)
            local = local.AddSeconds(-1);
        return local.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
    }

    public static DateTime? InvoiceOverdueAtUtc(DateTime? dueAt, DateOnly? milestoneDueDate = null)
    {
        if (dueAt is { } d)
        {
            if (d.TimeOfDay == TimeSpan.Zero)
                return DateOnly.FromDateTime(d).AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
            return DateTime.SpecifyKind(d, DateTimeKind.Utc);
        }
        return milestoneDueDate is { } md
            ? md.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7)
            : null;
    }

    public static bool IsUnpaidFinalInvoice(Invoice invoice) =>
        invoice.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal)
        && invoice.InvoiceStatus is "Issued" or "PartiallyPaid";

    public static long? ReadInvoiceId(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("invoiceId", out var property)
                && property.TryGetInt64(out var id)
                ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsShortageSettled(ContractMilestone milestone, IEnumerable<AuditLog> history) =>
        milestone.FulfillmentStatus == "Delivered"
        && milestone.AcceptedQuantity > 0
        && history.Any(a => a.Action == ShortageSettledAction
            && ReadMilestoneId(a.NewValue) == milestone.ContractMilestoneId);

    private static long? ReadMilestoneId(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("milestoneId", out var property)
                && property.TryGetInt64(out var id)
                ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static (string Terms, string? Changes) SplitAmendment(string terms)
    {
        var start = terms.IndexOf(AmendmentHeading, StringComparison.Ordinal);
        return start < 0
            ? (terms, null)
            : (
                terms[..start],
                terms[
                    (
                        terms.LastIndexOf(AmendmentHeading, StringComparison.Ordinal)
                        + AmendmentHeading.Length
                    )..
                ]
            );
    }

    public static bool Verified(string status) =>
        status is "Success" or "Successful" or "Succeeded" or "Paid" or "Completed";

    public static bool IsProcessedPayout(FarmerPayout payout) =>
        payout.PayoutStatus is "Processed" or "Paid"
        && payout.ProcessedAt.HasValue
        && !string.IsNullOrWhiteSpace(payout.BankTransferRef);

    public static bool OpenDispute(DisputeTicket ticket) =>
        ticket.TicketStatus is not ("Resolved" or "Closed" or "Rejected");

    /// <summary>UC-WB-07: a lot can be inspected only if it was dispatched on or before ValidUntil (Vietnam date).</summary>
    public static bool ShippedWithinValidity(Shipment shipment, DateOnly validUntil) =>
        shipment.ShippedAt is { } shipped && DateOnly.FromDateTime(shipped.AddHours(7)) <= validUntil;

    public static bool CanInspect(Shipment shipment) =>
        shipment.ShippedAt.HasValue
        && !shipment.ReceivedAt.HasValue
        && shipment.ShipmentStatus is ("InTransit" or "Shipping" or "Delivered")
        && shipment.ShipmentItems.Count > 0
        && shipment.ShipmentItems.All(item =>
            item.ReceivedQuantity == null && item.ReconciliationStatus == "Pending"
        );

    public static bool Confirmed(ContractSignature signature) =>
        signature.ConfirmationStatus == "Confirmed" && signature.ConfirmedAt.HasValue;

    public static bool CanRespondToTerms(ContractVersion version, long farmerUserId) =>
        version.VersionStatus == "Pending"
        && version.DepositReturnReason is null
        && version.FarmerProposedDeposit is null
        && version.ProposedByUserId != farmerUserId
        && !version.ContractSignatures.Any(x => x.PartyRole == "Farmer" && Confirmed(x));

    public static bool CanConfirmProposal(ContractVersion version, long farmerUserId) =>
        version.VersionStatus == "Pending"
        && (version.DepositReturnReason is not null || CanRespondToTerms(version, farmerUserId));

    public static int ResponseDays(OfftakeProposalRequest? proposal) =>
        proposal?.ReplyDays ?? proposal?.ResponseDays ?? 7;

    public static ContractVersion Current(OfftakeContext context) =>
        context.Contract.ContractVersions.Single(x =>
            x.VersionNo == context.Contract.CurrentVersionNo
        );

    public static IEnumerable<ContractLine> Lines(OfftakeContext context) =>
        Current(context).ContractLines;

    public static IEnumerable<ContractMilestone> Milestones(OfftakeContext context) =>
        Current(context).ContractMilestones;

    public static bool Feedback(string? text) => Text(text, 500);

    /// <summary>UC-WB-05: the deposit must be 10–80% of the goods value (quantity × unit price).</summary>
    public const int MinDepositRate = 10;
    public const int MaxDepositRate = 80;

    public static decimal GoodsValue(IEnumerable<ContractLine> lines) =>
        decimal.Round(lines.Sum(l => l.CommittedQuantity * (l.AgreedPrice ?? 0)), 0, MidpointRounding.AwayFromZero);

    public static decimal? DepositRate(decimal? deposit, decimal goodsValue) =>
        deposit is { } amount && goodsValue > 0
            ? decimal.Round(amount * 100 / goodsValue, 2, MidpointRounding.AwayFromZero) : null;

    public static bool DepositRateAllowed(decimal deposit, decimal goodsValue) =>
        goodsValue > 0
        && deposit >= decimal.Round(goodsValue * MinDepositRate / 100, 0, MidpointRounding.AwayFromZero)
        && deposit <= decimal.Round(goodsValue * MaxDepositRate / 100, 0, MidpointRounding.AwayFromZero);

    public static bool Text(string? text, int max = 1000) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= max;

    public static string Version(OfftakeContext context)
    {
        string input = JsonSerializer.Serialize(
            new
            {
                context.Contract.CurrentVersionNo,
                context.Contract.Status,
                History = context.History.LastOrDefault()?.AuditLogId,
                Disputes = context.Disputes.OrderBy(x => x.DisputeTicketId)
                    .Select(x => new { x.DisputeTicketId, x.TicketStatus, x.LastPartyReplyAt }),
                Signatures = Current(context)
                    .ContractSignatures.OrderBy(x => x.ContractSignatureId)
                    .Select(x => new
                    {
                        x.ContractSignatureId,
                        x.ConfirmationStatus,
                        x.ConfirmedAt,
                    }),
                Milestones = Milestones(context)
                    .OrderBy(x => x.ContractMilestoneId)
                    .Select(x => new
                    {
                        x.ContractMilestoneId,
                        x.DeliveredQuantity,
                        x.AcceptedQuantity,
                        x.PaidAmount,
                        x.PaymentStatus,
                        x.FulfillmentStatus,
                    }),
            }
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    public static bool AwaitingResponse(string status) =>
        status is "PendingApproval" or "Proposed" or "Pending" or "PendingConfirmation"
            or "Negotiating" or "UnderNegotiation";

    public static bool Expired(ContractVersion version, DateTime now) =>
        version.VersionStatus == "Expired"
        || (version.VersionStatus == "Pending" && version.ResponseDueAtUtc <= now);

    public static decimal GoodsValue(ContractVersion version) =>
        version.ContractMilestones.Where(x => x.DeliveryQuantity > 0).Sum(x => x.Amount);

    public static bool ValidDeposit(ContractVersion version, decimal? amount) =>
        amount.HasValue && amount >= 0 && amount <= GoodsValue(version)
        && amount < 10000000000000000m && decimal.Truncate(amount.Value) == amount;

    public static DateTime? DepositDeadline(ContractVersion version, DateTime signedAt, int days = 3)
    {
        var delivery = version.ContractMilestones.Where(x => x.DeliveryQuantity > 0)
            .Select(x => (DateOnly?)x.DueDate).Min();
        return delivery.HasValue ? DepositDeadline(delivery.Value, signedAt, days) : null;
    }

    public static DateTime? DepositDeadline(DateOnly delivery, DateTime signedAt, int days)
    {
        var day = DateOnly.FromDateTime(signedAt.AddHours(7));
        while (days > 0 && day < delivery)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                days--;
        }
        return days == 0 && day < delivery
            ? day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7)
            : null;
    }

    public static decimal RemainingSeasonCapacity(OfftakeContext context, CropSeason season) =>
        SeasonCapacity.NewCommitments(season,
            context.OtherCommitments.Where(x => x.CropSeasonId == season.CropSeasonId),
            context.PreOrderCommitments.Where(x => x.CropSeasonId == season.CropSeasonId),
            null, DateTime.UtcNow) ?? 0;

    public static bool WithinTolerance(decimal accepted, decimal commitment) =>
        commitment > 0 && accepted >= commitment * .95m && accepted <= commitment * 1.05m;

    public string? ValidateConfirmation(OfftakeContext context, long? seasonId, int version)
    {
        if (!seasonId.HasValue || version <= 0)
            return "MSG02";
        if (version != context.Contract.CurrentVersionNo)
            return "MSG163";
        if (Expired(Current(context), DateTime.UtcNow))
        {
            return "MSG-OC-09";
        }
        if (!AwaitingResponse(context.Contract.Status)
            || !CanConfirmProposal(Current(context), context.Contract.FarmerProfile.UserId))
        {
            return "MSG131";
        }
        var season = context.Seasons.SingleOrDefault(x => x.CropSeasonId == seasonId);
        return season is null ? "MSG120" : SeasonEligibilityError(context, season);
    }

    public static string? SeasonEligibilityError(OfftakeContext context, CropSeason season)
    {
        var lines = Lines(context).ToList();
        if (lines.Count == 0 || lines.Any(x => x.ProductId != season.ProductId)
            || FarmState.Closed(season.Status) || season.Status == "PostHarvestCare")
        {
            return "MSG120";
        }
        var requested = 0m;
        foreach (var line in lines)
        {
            if (line.CommittedQuantity <= 0
                || !TryConvertQuantity(line.CommittedQuantity, line.UnitSnapshot, season.YieldUnit,
                    out var converted))
            {
                return "MSG-OC-11";
            }
            if (line.Product is { WholesaleMinQuantity: > 0 } product
                && (!TryConvertQuantity(line.CommittedQuantity, line.UnitSnapshot, product.Unit,
                        out var productQuantity) || productQuantity < product.WholesaleMinQuantity))
            {
                return "MSG-OC-11";
            }
            requested += converted;
        }
        if (requested > RemainingSeasonCapacity(context, season))
        {
            return "MSG-OC-11";
        }
        var contract = context.Contract;
        if (contract.ValidFrom is { } start && contract.ValidUntil is { } end
            && (end < start || (start.Year < 9999 && end > start.AddMonths(12))
                || end.DayNumber - season.EstimatedHarvestDate.DayNumber > 60)
            || Milestones(context).Any(x => x.DeliveryQuantity > 0
                && x.DueDate < season.EstimatedHarvestDate))
        {
            return "MSG-OC-13";
        }
        return null;
    }

    public bool CanExecute(OfftakeContext context)
    {
        var signatures = Current(context).ContractSignatures;
        return signatures.Any(x => x.PartyRole == "Farmer" && Confirmed(x))
            && signatures.Any(x => x.PartyRole == "WholesaleBuyer" && Confirmed(x))
            && DepositPaid(context) >= context.Contract.DepositAmount;
    }

    public static decimal DepositPaid(OfftakeContext context) => DepositPaid(context.Contract);

    public static decimal DepositPaid(B2bcontract contract) =>
        contract
            .PaymentTransactions.Where(x =>
                x.PaymentPurpose.Contains("Deposit")
                && Verified(x.PaymentStatus)
                && x.PaidAt.HasValue
            )
            .Sum(x => x.Amount);

    public static DateOnly DepositDueDate(DateTime signedAt, int workingDays, DateOnly delivery)
    {
        var day = DateOnly.FromDateTime(signedAt.AddHours(7));
        var last = delivery.AddDays(-1);
        while (workingDays > 0 && day < last)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) workingDays--;
        }
        return day < last ? day : last;
    }

    public static ContractMilestone? PrepareDeposit(
        B2bcontract contract,
        ContractVersion version,
        DateTime signedAt
    )
    {
        var existing = version.ContractMilestones.SingleOrDefault(m =>
            m.MilestoneType == ContractPaymentRules.DepositType
        );
        if (existing is not null)
            return existing;

        // The Offtake proposal has one delivery. The deposit and delivery together must equal its original value.
        var milestones = version.ContractMilestones;
        var delivery = milestones.Count == 1 ? milestones.Single() : null;
        if (
            contract.DepositAmount <= 0
            || DepositPaid(contract) != 0
            || delivery
                is not {
                    MilestoneType: "DeliveryAndPayment",
                    PaidAmount: 0,
                    PaymentStatus: "Unpaid" or "Pending"
                }
            || delivery.Amount < contract.DepositAmount
        )
            return null;

        var deadline = contract.DepositDueAtUtc
            ?? DepositDeadline(version, signedAt, OfftakeService.ReadSnapshot(version)?.DepositDays ?? 3);
        if (!deadline.HasValue)
            return null;

        delivery.Amount -= contract.DepositAmount;
        if (delivery.Amount == 0)
            delivery.PaymentStatus = ContractLineStatuses.Paid;
        var deposit = new ContractMilestone
        {
            B2bcontractId = contract.B2bcontractId,
            MilestoneTitle = DepositTitle,
            MilestoneType = ContractPaymentRules.DepositType,
            Amount = contract.DepositAmount,
            DueDate = DateOnly.FromDateTime(deadline.Value.AddHours(7).AddTicks(-1)),
            FulfillmentStatus = "Pending",
            PaymentStatus = "Unpaid",
        };
        version.ContractMilestones.Add(deposit);
        return deposit;
    }

    public bool PreserveAcceptedCommitments(OfftakeContext context) =>
        !context.Contract.SellerOrders.SelectMany(x => x.Shipments).Any()
        && !context.Contract.PaymentTransactions.Any(x => Verified(x.PaymentStatus))
        && !context.Disputes.Any(OpenDispute);

    public string? ValidateDispatch(OfftakeContext context, DispatchContractDeliveryRequest input)
    {
        if (
            input.MilestoneId <= 0
            || input.BatchQuantities == null
            || input.BatchQuantities.Count == 0
        )
            return "MSG02";
        if (context.Contract.Status != "Active")
            return "MSG131";
        if (DepositPaid(context) < context.Contract.DepositAmount)
            return "MSG152";
        if (!CanExecute(context))
            return "MSG131";
        var milestone = OfftakeContractRules
            .Milestones(context)
            .SingleOrDefault(x => x.ContractMilestoneId == input.MilestoneId);
        var line = OfftakeContractRules
            .Lines(context)
            .SingleOrDefault(x => x.ContractLineId == milestone?.ContractLineId);
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        if (
            milestone == null
            || line == null
            || milestone.DeliveryQuantity is not > 0
            || context.Contract.ValidFrom > today
            || context.Contract.ValidUntil < today
        )
            return "MSG120";
        if (
            input.BatchQuantities == null
            || input.BatchQuantities.Count is < 1 or > 50
            || input.BatchQuantities.Select(x => x.HarvestBatchId).Distinct().Count()
                != input.BatchQuantities.Count
            || input.BatchQuantities.Any(x =>
                x.Quantity <= 0
                || x.Quantity > 999999999999m
                || x.Quantity != decimal.Round(x.Quantity, 3)
            )
        )
            return "MSG120";
        decimal quantity = input.BatchQuantities.Sum(x => x.Quantity);
        if (line.AgreedPrice.HasValue && quantity * line.AgreedPrice.Value > 9999999999999999.99m)
            return "MSG120";
        if (quantity > RemainingToDispatch(context, milestone))
            return "MSG120";
        foreach (var selected in input.BatchQuantities)
        {
            var batch = context.Batches.SingleOrDefault(x =>
                x.HarvestBatchId == selected.HarvestBatchId
            );
            if (
                batch == null
                || batch.ProductId != line.ProductId
                || batch.CropSeasonId != line.CropSeasonId
                || batch.ActualHarvestDate == null
                || batch.ActualHarvestDate > today
                || batch.StockEnteredAt == null
                || batch.ExpirationDate <= today
                || batch.TraceabilityQrcode is not { IsRevoked: false }
                || batch.Status is not ("Available" or "InStock" or "Harvested" or "In Stock")
                || batch.AvailableQuantity <= 0
            )
                return "MSG139";
            if (
                !TryStockQuantity(
                    selected.Quantity,
                    line.UnitSnapshot,
                    line.Product.Unit,
                    out var stockQuantity
                )
            )
                return "MSG120";
            // AvailableQuantity already excludes the quantities held by retail checkout.
            if (stockQuantity > batch.AvailableQuantity)
                return "MSG139";
        }
        return null;
    }

    public static decimal RemainingToDispatch(OfftakeContext context, ContractMilestone milestone)
    {
        if (milestone.DeliveryQuantity is not > 0 || milestone.FulfillmentStatus == "Delivered")
            return 0;
        var line = Lines(context).SingleOrDefault(x => x.ContractLineId == milestone.ContractLineId);
        if (line is null)
            return 0;

        decimal accounted = AccountedDispatch(milestone, !HasOpenShipmentDispute(milestone));
        decimal lineAccounted = Milestones(context)
            .Where(x => x.ContractLineId == line.ContractLineId)
            .Sum(x => AccountedDispatch(x, !HasOpenShipmentDispute(x)));
        bool HasOpenShipmentDispute(ContractMilestone item)
        {
            var sellerOrderIds = item.Shipments.Select(s => s.SellerOrderId).ToHashSet();
            return context.Disputes.Any(d => d.SellerOrderId is long id
                && sellerOrderIds.Contains(id) && OpenDispute(d));
        }

        return Math.Max(0, Math.Min(
            milestone.DeliveryQuantity.Value - accounted,
            line.CommittedQuantity - lineAccounted));
    }

    // Only the final, unaccepted part of a reconciled shipment can be replaced.
    // New shipments awaiting inspection still consume the remaining commitment.
    private static decimal AccountedDispatch(ContractMilestone milestone, bool allowReplacement)
    {
        if (!allowReplacement)
            return milestone.DeliveredQuantity;
        decimal rejected = milestone.Shipments
            .SelectMany(x => x.ShipmentItems)
            .Where(x => x.ReconciliationStatus == "Resolved" && x.AcceptedQuantity.HasValue)
            .Sum(x => Math.Max(0, x.ShippedQuantity - x.AcceptedQuantity!.Value));
        return Math.Max(0, milestone.DeliveredQuantity - rejected);
    }

    public static bool TryConvertQuantity(
        decimal quantity,
        string from,
        string to,
        out decimal converted
    )
    {
        converted = 0;
        try
        {
            converted = FarmState.ConvertUnit(quantity, from, to);
            return converted >= 0;
        }
        catch (AgriSustain.Application.Common.FarmRuleException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public static bool TryStockQuantity(
        decimal quantity,
        string contractUnit,
        string batchUnit,
        out decimal stockQuantity
    ) =>
        TryConvertQuantity(quantity, contractUnit, batchUnit, out stockQuantity)
        && stockQuantity is > 0 and <= 999999999999999m
        && decimal.Round(stockQuantity, 3) == stockQuantity;

    public bool CanComplete(OfftakeContext context) => CompletionBlocker(context) is null;

    public static string? CompletionBlocker(OfftakeContext context)
    {
        if (context.Contract.Status != "Active")
            return "MSG-OC-07";
        if (context.Disputes.Any(OpenDispute))
            return "MSG156";
        if (context.Contract.ContractTerminationRequest?.RequestStatus is "Pending" or "PendingReview")
            return "MSG-OC-06";

        var milestones = Milestones(context).ToList();
        if (milestones.Count == 0 || milestones.Any(x =>
            x.DeliveryQuantity > 0
            && (x.FulfillmentStatus != "Delivered" || x.DeliveredQuantity < x.AcceptedQuantity
                || (x.AcceptedQuantity < x.DeliveryQuantity
                    && !WithinTolerance(x.AcceptedQuantity, x.DeliveryQuantity.Value)
                    && !IsShortageSettled(x, context.History)))))
            return "MSG-OC-02";

        var items = milestones
            .SelectMany(x => x.Shipments)
            .SelectMany(x => x.ShipmentItems)
            .ToList();
        if (
            items.Count == 0
            || items.Any(x =>
                x.ReconciliationStatus is not ("Accepted" or "Reconciled" or "Resolved")
                || x.AcceptedQuantity == null
                || x.ReceivedQuantity == null
                || x.AcceptedQuantity > x.ReceivedQuantity
                || x.ReceivedQuantity > x.ShippedQuantity
            )
        )
            return "MSG-OC-02";
        if (
            context.Refunds.Any(x =>
                x.RefundStatus
                    is not ("Success" or "Successful" or "Succeeded" or "Completed" or "Rejected")
            )
        )
            return "MSG-OC-05";
        if (
            milestones.Any(x =>
                x.AcceptedQuantity > 0 && !x.Invoices.Any(i => i.InvoiceStatus != "Cancelled")
            )
        )
            return "MSG-OC-03";
        if (milestones.Any(x => x.Amount > 0 && x.PaymentStatus != "Paid"))
            return "MSG-OC-03";

        decimal invoiced = milestones
            .SelectMany(x => x.Invoices)
            .Where(x => x.InvoiceStatus != "Cancelled")
            .Sum(x => x.TotalAmount);
        decimal verifiedReceipts = context
            .Contract.PaymentTransactions.Where(x => Verified(x.PaymentStatus) && x.PaidAt != null)
            .Sum(x => x.Amount);
        decimal completedRefunds = context
            .Refunds.Where(x => Verified(x.RefundStatus) && x.ProcessedAt != null)
            .Sum(x => x.Amount);
        if (invoiced > verifiedReceipts - completedRefunds)
            return "MSG-OC-03";
        decimal applied = context
            .Contract.PaymentTransactions.SelectMany(x => x.ContractDepositAllocations)
            .Sum(x => x.PaymentInvoiceAllocations.Sum(a => a.Amount));
        decimal refunded = context.Refunds.Where(x => Verified(x.RefundStatus)).Sum(x => x.Amount);
        return DepositPaid(context) <= applied + refunded ? null : "MSG-OC-04";
    }
}
