using AgriSustain.Application.DTOs.Complaints;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace AgriSustain.Application.Services.Complaints;

/// <summary>
/// Return / refund policy for retail (single) orders, summarised in
/// _diagrams/Return-Policy/Chinh-sach-tra-hang-hoan-tien.md. Fresh produce is never sent back: an accepted
/// request is a refund without return (like TikTok Shop for fresh food), paid by Finance from a manual refund
/// request (UC-FIN-03). The parameters are read from configuration, as <see cref="FulfillmentRules"/> does.
/// </summary>
public sealed class ReturnPolicyRules(IConfiguration? configuration = null)
{
    /// <summary>Only resolution offered for fresh produce: refund without sending the goods back.</summary>
    public const string RefundWithoutReturn = "RefundWithoutReturn";

    /// <summary>
    /// Hours after delivery during which the RetailCustomer may ask for a refund
    /// (Orders:Returns:RequestWindowHours, default 48, between 1 and 720).
    /// </summary>
    public int RequestWindowHours =>
        Math.Clamp(
            configuration?.GetValue("Orders:Returns:RequestWindowHours",
                OrderFeedbackRules.DefaultRequestWindowHours)
                ?? OrderFeedbackRules.DefaultRequestWindowHours,
            1,
            720);

    /// <summary>
    /// Hours the farm has to accept the request or contest it with evidence
    /// (Orders:Returns:FarmerResponseHours, default 48, between 1 and 168). A farm that stays silent loses the
    /// case: the timeout job applies BR-CS-02 (full refund).
    /// </summary>
    public int FarmerResponseHours =>
        Math.Clamp(configuration?.GetValue("Orders:Returns:FarmerResponseHours", 48) ?? 48, 1, 168);

    public TimeSpan FarmerResponseWindow => TimeSpan.FromHours(FarmerResponseHours);

    /// <summary>
    /// The decision recorded when the farm accepts the request: the lines and quantities the RetailCustomer asked
    /// for (<see cref="OrderFeedbackRules.RequestedRefundLines"/>). A request for the whole seller order is a full
    /// refund (delivery fee included); otherwise a partial refund of the paid value of those quantities.
    /// The farm is the party at fault because it agreed to the claim.
    /// </summary>
    /// <param name="ticket">Complaint with its seller order and lines loaded.</param>
    /// <param name="note">Optional note of the farm.</param>
    public static ResolveComplaintRequest FarmerAcceptance(DisputeTicket ticket, string? note)
    {
        var seller = ticket.SellerOrder
            ?? throw new InvalidOperationException($"Complaint {ticket.DisputeTicketId} has no seller order.");
        var lines = OrderFeedbackRules.RequestedRefundLines(ticket, seller);
        string reason = "Nông trại chấp nhận yêu cầu hoàn tiền (không cần trả hàng)"
            + (string.IsNullOrWhiteSpace(note) ? "." : ": " + note.Trim());
        return OrderFeedbackRules.IsWholeSellerOrder(lines, seller)
            ? new ResolveComplaintRequest(ComplaintResolutions.FullRefund, ComplaintParties.Seller, null, reason)
            : new ResolveComplaintRequest(ComplaintResolutions.PartialRefund, ComplaintParties.Seller,
                lines.Select(line => new RefundItemRequest(line.OrderItemId, line.Quantity)).ToList(),
                reason);
    }

    /// <summary>
    /// What the farm would refund by accepting: the paid value of the requested quantities, or the seller order's
    /// final amount for a whole-order request. Shown to the farm before it decides; Finance's cap (BR-CS-04) is
    /// applied when the refund is created.
    /// </summary>
    public static decimal RequestedRefundAmount(DisputeTicket ticket)
    {
        var seller = ticket.SellerOrder!;
        var lines = OrderFeedbackRules.RequestedRefundLines(ticket, seller);
        if (OrderFeedbackRules.IsWholeSellerOrder(lines, seller))
        {
            return seller.FinalAmount;
        }
        return lines.Sum(line => seller.RefundValueOf(
            seller.OrderItems.Single(item => item.OrderItemId == line.OrderItemId), line.Quantity));
    }
}
