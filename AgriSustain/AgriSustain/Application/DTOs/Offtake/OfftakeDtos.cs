using System.Text.Json.Serialization;

namespace AgriSustain.Application.DTOs.Offtake;

public sealed record OfftakeProposalRequest(
    Guid RequestId,
    long FarmerId,
    long ProductId,
    decimal Quantity,
    decimal UnitPrice,
    DateOnly ValidFrom,
    DateOnly ValidUntil,
    DateOnly DeliveryDate,
    string? DeliveryTerms,
    string? PaymentTerms,
    decimal DepositAmount = 0
)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReplyDays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DepositDays { get; init; }

    // Quantity and UnitPrice use the product unit. Older snapshots may retain a display unit.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? QuantityUnit { get; init; }

    public int? ResponseDays { get; init; }
}

public sealed record OfftakeProposalReceipt(long Id, string Code);

public sealed record OfftakeDraft(
    string Code,
    int Version,
    DateTime CreatedAt,
    OfftakeProposalRequest Proposal,
    OfftakeProduct? Product
)
{
    public bool IsRejected { get; init; }
    public string? RevisionReason { get; init; }
    public string? RevisionChanges { get; init; }
}

public sealed record OfftakeProduct(
    long Id,
    long FarmerId,
    string Farmer,
    string Name,
    string Category,
    string Unit,
    string? ImageUrl
)
{
    public decimal MinimumQuantity { get; init; }
    public decimal AvailableQuantity { get; init; }
    public DateOnly? LatestHarvest { get; init; }
    [JsonIgnore]
    public IReadOnlyList<OfftakeSeasonCapacity>? EligibleSeasons { get; init; }
    public IReadOnlyList<OfftakeQuantityUnit> QuantityUnits => [new(Unit, 1)];
}

public sealed record OfftakeSeasonCapacity(DateOnly Harvest, decimal AvailableQuantity);

public sealed record OfftakeQuantityUnit(string Unit, decimal Factor)
{
    private static readonly OfftakeQuantityUnit[] WeightUnits =
    [
        new("g", 0.001m),
        new("kg", 1),
        new("yến", 10),
        new("tạ", 100),
        new("tấn", 1000),
    ];
    private static readonly OfftakeQuantityUnit[] VolumeUnits = [new("ml", 0.001m), new("lít", 1)];

    public static IReadOnlyList<OfftakeQuantityUnit> For(string productUnit)
    {
        foreach (var family in new[] { WeightUnits, VolumeUnits })
        {
            var basis = family.FirstOrDefault(choice =>
                string.Equals(choice.Unit, productUnit, StringComparison.OrdinalIgnoreCase)
            );
            if (basis is not null)
            {
                return family
                    .Select(choice =>
                        choice == basis
                            ? new OfftakeQuantityUnit(productUnit, 1)
                            : new OfftakeQuantityUnit(choice.Unit, choice.Factor / basis.Factor)
                    )
                    .ToArray();
            }
        }
        return [new(productUnit, 1)];
    }
}

public sealed record OfftakeCatalog(IReadOnlyList<OfftakeProduct> Products, string? SupportEmail, bool HasMore = false)
{
    public const int PageSize = 20;
}

public sealed record OfftakeTrackingQuery(
    string? Keyword = null,
    string? Status = null,
    string? Product = null,
    DateOnly? From = null,
    DateOnly? To = null,
    int Page = 1,
    int PageSize = 10
);

public sealed record OfftakeTrackingPage(
    IReadOnlyList<OfftakeTrackingRow> Items,
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<OfftakeStatusCount> StatusCounts
);

public sealed record OfftakeStatusCount(string Status, int Count);

public sealed record OfftakeTrackingRow
{
    public long Id { get; init; }
    public required string Code { get; init; }
    public string? Partner { get; init; }
    public string? Product { get; init; }
    public string? ImageUrl { get; init; }
    public decimal? Quantity { get; init; }
    public string? Unit { get; init; }
    public decimal? Value { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateOnly? DeliveryFrom { get; init; }
    public DateOnly? DeliveryTo { get; init; }
    public required string Status { get; init; }
    public bool CanEditRevision { get; init; }
}

public sealed record OfftakeTrackingDetail(
    string Code,
    string Status,
    string? Partner,
    int? Version,
    string? Terms,
    string? PaymentTerms,
    decimal? Deposit,
    DateOnly? ValidFrom,
    DateOnly? ValidUntil,
    IReadOnlyList<OfftakeLine> Lines,
    IReadOnlyList<OfftakeDelivery> Milestones,
    IReadOnlyList<OfftakeShipment> Shipments,
    IReadOnlyList<OfftakeInvoice> Invoices,
    IReadOnlyList<OfftakeConfirmation> Confirmations
)
{
    public DateOnly? DepositDue { get; init; }
    public DateTime? RejectedAt { get; init; }
    public bool DepositOverdue { get; init; }
    public IReadOnlyList<OfftakeVersionSummary> Versions { get; init; } = [];
    public TerminationView? Termination { get; init; }
    public OfftakeDocumentDetails? Document { get; init; }
    public bool CanEditRevision { get; init; }
    public int? RemainingResubmissions { get; init; }
    public string? AwaitingTermsParty { get; init; }
    public int? DepositWindowDays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanWithdraw { get; init; }
    public bool DepositConfirmed { get; init; }
    public bool CanConfirmFarmerDeposit { get; init; }
    public int? ConfirmationVersion { get; init; }
    public decimal? ConfirmationDeposit { get; init; }
    /// <summary>UC-WB-05: goods value (quantity × unit price) and deposit rate (%) of the version to confirm.</summary>
    public decimal? ConfirmationGoodsValue { get; init; }
    public decimal? ConfirmationDepositRate { get; init; }
    public decimal? GoodsValue { get; init; }
    public decimal? DepositRate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ConfirmationDueAtUtc { get; init; }
    public DateTime? ResponseDueAtUtc { get; init; }
    public string? FeedbackReason { get; init; }
    public string? DepositRevisionReason { get; init; }
    public string? ConfirmationDepositReason { get; init; }
    public string? ProposedChanges { get; init; }
    public IReadOnlyList<OfftakeSeasonProgress> Production { get; init; } = [];
    public IReadOnlyList<OfftakeContractEvent> DeliveryEvents { get; init; } = [];
    public IReadOnlyList<OfftakeDiscrepancy> Discrepancies { get; init; } = [];
}

public sealed record OfftakeVersionSummary(int Version, DateTime CreatedAt, string Status, string? Feedback)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Deposit { get; init; }
}

public sealed record OfftakeSeasonProgress(
    string Product,
    string Season,
    string Status,
    DateOnly EstimatedHarvest,
    DateOnly? ActualHarvest,
    decimal Harvested,
    string Unit,
    bool BehindSchedule,
    IReadOnlyList<OfftakeProductionLog> Logs
);

public sealed record OfftakeProductionLog(DateTime Date, string Activity, string? Description);

public sealed record OfftakeContractEvent(
    string Action,
    DateTime At,
    string? Reason,
    DateOnly? ProposedDate,
    decimal? Quantity
);

public sealed record OfftakeDiscrepancy(
    long Id,
    long? SellerOrderId,
    string Status,
    string? Description,
    string? Resolution,
    IReadOnlyList<OfftakeDiscrepancyReply> Replies,
    IReadOnlyList<OfftakeEvidence> Evidence
)
{
    /// <summary>
    /// UC-WB-07 shared DSP status: Discussing, PendingReview, UnderReview, WaitingEvidence, Resolved or Agreed.
    /// </summary>
    public string DisplayStatus { get; init; } = Status;
    public long? ShipmentId { get; init; }
    public DateTime CreatedAt { get; init; }
    /// <summary>48-hour reminder deadline; passing it never settles the case.</summary>
    public DateTime? ResponseDueAt { get; init; }
    public bool BilateralResponseExpired { get; init; }
    /// <summary>Farmer or WholesaleBuyer that owes the next reply, if any.</summary>
    public string? AwaitingParty { get; init; }
    /// <summary>Messages the parties exchanged on the case, oldest first.</summary>
    public bool Referred { get; init; }
    public string? Finding { get; init; }
    public OfftakeDisputeDecision? Decision { get; init; }
    public IReadOnlyList<OfftakeDisputeMessage> Messages { get; init; } = [];
    /// <summary>Evidence requests Support raised on the case, oldest first.</summary>
    public IReadOnlyList<OfftakeDisputeRequest> Requests { get; init; } = [];
}

/// <summary>A Support request for more evidence: who must answer, by when, and whether it was answered.</summary>
public sealed record OfftakeDisputeRequest(long Id, string Party, string? Note, DateTime RequestedAt, DateTime? DueAt, string Status);

public sealed record OfftakeDiscrepancyReply(
    long ShipmentItemId,
    decimal? Quantity,
    string Resolution,
    string? Reason,
    DateTime At
);

public sealed record OfftakeDisputeMessage(bool FromBuyer, DateTime At, string? Note, int Files)
{
    /// <summary>Quantity the sender proposed, if any.</summary>
    public decimal? Quantity { get; init; }
    /// <summary>Evidence rows attached to this message (ids from the case evidence list).</summary>
    public IReadOnlyList<long> EvidenceIds { get; init; } = [];
    /// <summary>Opening, Message or Referral.</summary>
    public string Kind { get; init; } = "Message";
}

public sealed record OfftakeEvidence(long Id, bool FromBuyer, string? Description, DateTime? SubmittedAt = null);

public sealed record OfftakeInspectionLine(
    long ItemId,
    decimal Received,
    decimal Accepted,
    string? Grade = null
);

public sealed record OfftakeInspectionRequest(
    IReadOnlyList<OfftakeInspectionLine> Items,
    string? Reason,
    IReadOnlyList<string>? Evidence,
    bool SettleWithinTolerance = false
);

public sealed record OfftakeInspectionResult(long? TicketId);

public sealed record OfftakeDiscrepancyDecision(bool Accept, string? Reason, DateTime? ReplyAt,
    bool SettleWithinTolerance = true);

/// <summary>UC-WB-07: buyer confirms settling an under-delivered milestone at its actual accepted quantity.</summary>
public sealed record OfftakeShortageSettlementRequest(
    string? Reason, long? ProposalId = null, bool OutsideSettlementConfirmed = false);

public sealed record OfftakeTerminationRequest(
    long Id,
    string Status,
    string Reason,
    bool HasEvidence,
    DateTime RequestedAt,
    DateTime? ResolvedAt,
    decimal? SettlementAmount,
    bool CanDecide
)
{
    public string? Kind { get; init; }
    public string? SettlementProposal { get; init; }
}

public sealed record OfftakeBuyerTerminationRequest(string? RequestKind, string? Reason,
    string? SettlementProposal, decimal? RefundAmount, IReadOnlyList<string>? Evidence);

/// <summary>UC-WB-05: reason for cancelling a submitted contract before activation (not needed for a draft).</summary>
public sealed record OfftakeCancelRequest(string? Reason);

public sealed record OfftakeTerminationDecision(bool Approve, string? Reason = null, long? RequestId = null);

public sealed record OfftakeDocumentDetails(
    OfftakeParty Supplier,
    OfftakeParty Buyer,
    IReadOnlyList<OfftakeDelivery> DeliverySchedule,
    DateTime VersionCreatedAt
);

public sealed record OfftakeParty(
    string Name,
    string Representative,
    string Address,
    string? TaxCode
);

public sealed record OfftakeLine(
    string Product,
    decimal Quantity,
    string Unit,
    decimal? UnitPrice,
    string? PriceFormula,
    string? Quality = null,
    decimal? DisplayQuantity = null,
    string? DisplayUnit = null
);

public sealed record OfftakeDelivery(
    string Title,
    DateOnly DueDate,
    decimal? Quantity,
    decimal Delivered,
    decimal Accepted,
    string Status,
    string PaymentStatus
)
{
    public long Id { get; init; }
    public bool CanSettleShortage { get; init; }
    public bool ShortageSettled { get; init; }
    public long? ShortageProposalId { get; init; }
}

public sealed record OfftakeShipment(
    string? TrackingNumber,
    DateTime? PlannedAt,
    DateTime? ShippedAt,
    DateTime? DeliveredAt,
    string Status
)
{
    public long Id { get; init; }
    public long SellerOrderId { get; init; }
    public bool CanInspect { get; init; }
    public DateTime? InspectionDueAt { get; init; }
    public bool InspectionOverdue { get; init; }
    public IReadOnlyList<OfftakeShipmentLine> Items { get; init; } = [];
}

public sealed record OfftakeShipmentLine(
    long Id,
    string Product,
    string Batch,
    string Unit,
    decimal Shipped,
    decimal? Received,
    decimal? Accepted,
    string? Grade,
    string Status
);

public sealed record OfftakeInvoice(
    string Number,
    DateTime IssuedAt,
    DateTime? DueAt,
    decimal Amount,
    string Status
)
{
    public long Id { get; init; }
    public long? MilestoneId { get; init; }
    public bool CanPay { get; init; }
    public DateTime? OverdueAtUtc { get; init; }
    public bool IsOverdue { get; init; }
    public bool OverdueReminderElapsed { get; init; }
    public bool SupportRequested { get; init; }
}

public sealed record OfftakeConfirmation(
    string Role,
    DateTime? ConfirmedAt,
    string Status,
    string? ConfirmedBy = null
);
