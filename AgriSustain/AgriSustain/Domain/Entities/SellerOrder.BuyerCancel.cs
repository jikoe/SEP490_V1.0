namespace AgriSustain.Domain.Entities;

/// <summary>
/// Retail customer cancellation (Infrastructure/Data/20261205-retail-order-cancel.sql). A request is kept on the seller
/// order while the farm decides: Requested → Approved (the farm part is cancelled and refunded) or Declined.
/// </summary>
public partial class SellerOrder
{
    public const string CancelRequested = "Requested";
    public const string CancelApproved = "Approved";
    public const string CancelDeclined = "Declined";

    public string? CancelRequestStatus { get; set; }

    public string? CancelRequestReason { get; set; }

    public DateTime? CancelRequestedAt { get; set; }

    public DateTime? CancelRespondedAt { get; set; }
}

/// <summary>
/// What a retail customer may do to cancel one farm part of an order:
/// Unpaid — the whole order is still awaiting payment and is cancelled at once;
/// Cancel — paid, the farm has not confirmed yet: cancelled at once with a full refund request;
/// Request — the farm confirmed or is preparing: the customer asks and the farm approves or declines;
/// null — handed to delivery, closed, a pre-order (own rules) or a contract order.
/// </summary>
public static class RetailCancelRules
{
    public const string Unpaid = "Unpaid";
    public const string Cancel = "Cancel";
    public const string Request = "Request";

    public static string? Mode(Order order, SellerOrder seller)
    {
        if (order.IsPreOrder || order.OrderType != "Retail" || seller.B2bcontractId.HasValue)
        {
            return null;
        }
        if (order.OrderStatus == "PendingPayment")
        {
            return seller.Status == "PendingPayment" ? Unpaid : null;
        }
        return seller.Status switch
        {
            "Pending" => Cancel,
            "Confirmed" or "Preparing" or "ReadyToShip" or "Ready"
                when seller.CancelRequestStatus is not (SellerOrder.CancelRequested or SellerOrder.CancelDeclined)
                => Request,
            _ => null
        };
    }
}
