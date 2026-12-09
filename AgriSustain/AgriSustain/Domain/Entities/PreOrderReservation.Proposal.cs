namespace AgriSustain.Domain.Entities;

/// <summary>
/// UC-FAR-05 / UC-RC-09 "deliver later" proposal (20261206-preorder-wait-proposal.sql): the harvest covers only part of
/// a pre-order, the Farmer keeps that part for the customer and proposes a date to deliver the whole quantity; the
/// customer waits, takes the part now (shortfall refunded) or cancels (100% refund).
/// </summary>
public partial class PreOrderReservation
{
    /// <summary>Quantity kept for the customer when the proposal was made.</summary>
    public decimal? ProposedQuantity { get; set; }

    /// <summary>Day the Farmer promises to deliver the whole quantity (at most 7 days after the proposal).</summary>
    public DateOnly? ProposedDeliveryDate { get; set; }

    /// <summary>Farmer's reason shown to the customer.</summary>
    public string? ProposalNote { get; set; }

    public DateTime? ProposedAt { get; set; }

    /// <summary>Pending, Wait, Partial, Cancel (PreOrderRules.Proposal*).</summary>
    public string? ProposalDecision { get; set; }

    public DateTime? ProposalDecidedAt { get; set; }
}
