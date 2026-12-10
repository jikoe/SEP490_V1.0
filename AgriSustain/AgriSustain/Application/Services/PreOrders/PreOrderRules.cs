using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// Pure rules of retail pre-order (BR-PRE-01 to BR-PRE-06). Dates are Vietnam calendar dates; StartDate is the first
/// selling day and EndDate the order cut-off day of a campaign.
/// </summary>
public static class PreOrderRules
{
    private static readonly System.Globalization.CultureInfo Vi = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Money in Vietnamese format for notices and messages: 16.900 đ.</summary>
    public static string Vnd(decimal amount) => amount.ToString("#,0", Vi) + " đ";

    public const string Draft = "Draft";
    public const string Upcoming = "Upcoming";
    public const string Active = "Active";
    public const string Closed = "Closed";
    public const string Fulfilling = "Fulfilling";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static readonly string[] Statuses = [Draft, Upcoming, Active, Closed, Fulfilling, Completed, Cancelled];

    /// <summary>Filter groups on the Farmer list: Running = Upcoming + Active, Delivering = Closed + Fulfilling,
    /// Ended = Completed + Cancelled. A single status is still accepted.</summary>
    public const string FilterRunning = "Running";
    public const string FilterDelivering = "Delivering";
    public const string FilterEnded = "Ended";

    /// <summary>Groups of a pre-order's seller-order status on the Farmer "Pre-orders" list.</summary>
    public static readonly string[] OrderGroups = ["AwaitingPayment", "AwaitingHarvest", "Processing", "Done", "Cancelled"];

    public static string OrderGroup(string sellerStatus) => sellerStatus switch
    {
        "PendingPayment" => "AwaitingPayment",
        AwaitingHarvest => "AwaitingHarvest",
        "Pending" or "Confirmed" or "Preparing" or "ReadyToShip" or "Ready" or "Shipping" or "InTransit" => "Processing",
        "Cancelled" or "Rejected" => "Cancelled",
        _ => "Done"
    };

    /// <summary>Statuses a list filter stands for: empty for no filter, null for an unknown filter.</summary>
    public static string[]? FilterStatuses(string? filter) => filter switch
    {
        null or "" => [],
        FilterRunning => [Upcoming, Active],
        FilterDelivering => [Closed, Fulfilling],
        FilterEnded => [Completed, Cancelled],
        _ when Statuses.Contains(filter) => [filter],
        _ => null
    };

    /// <summary>Order type, order status and item status used by a pre-order.</summary>
    public const string OrderType = "PreOrder";
    public const string AwaitingHarvest = "AwaitingHarvest";
    public const string ItemPreOrdered = "PreOrdered";

    /// <summary>Reservation statuses: Reserved until paid, Confirmed when paid, Released when unpaid in time.</summary>
    public const string Reserved = "Reserved";
    public const string Confirmed = "Confirmed";
    public const string Released = "Released";
    public const string ReservationCancelled = "Cancelled";

    /// <summary>"Deliver later" proposal states (PreOrderReservation.ProposalDecision).</summary>
    public const string ProposalPending = "Pending";
    public const string ProposalWait = "Wait";
    public const string ProposalPartial = "Partial";
    public const string ProposalCancel = "Cancel";

    /// <summary>A customer answers a late-delivery proposal within this many hours (fresh goods).</summary>
    public const int ProposalReplyHours = 24;

    /// <summary>BR-PRE-07: the delivery window (Giao từ – Giao đến) spans at most this many days, both ends included.</summary>
    public const int DeliveryWindowMaxDays = 3;

    /// <summary>BR-PRE-08: a pre-order not delivered this many days after Giao đến is settled by the system.</summary>
    public const int LateHardDays = 3;

    /// <summary>Delivery time assumed when checking shelf life (Goship estimate).</summary>
    public const int ShippingDays = 2;

    /// <summary>BR-PRE-09: the customer still has at least this many days of shelf life when the goods arrive.</summary>
    public const int MinShelfDaysOnArrival = 5;

    /// <summary>Delivery window length in days, both ends included.</summary>
    public static int WindowDays(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber + 1;

    /// <summary>The pre-order is late from the day after Giao đến (customer may cancel 100% or take the part kept).</summary>
    public static bool IsLate(PreOrderCampaign campaign, DateOnly today) =>
        campaign.DeliveryTo is DateOnly to && today > to;

    /// <summary>Last day the Farmer may still complete a late pre-order (Giao đến + 3).</summary>
    public static DateOnly? HardDeadline(PreOrderCampaign campaign) => campaign.DeliveryTo?.AddDays(LateHardDays);

    /// <summary>BR-PRE-09: a batch shipped on <paramref name="shipDate"/> arrives with enough shelf life left.</summary>
    public static bool FreshEnough(HarvestBatch batch, DateOnly shipDate) =>
        batch.ExpirationDate is not DateOnly expires
        || expires >= shipDate.AddDays(ShippingDays + MinShelfDaysOnArrival);

    /// <summary>
    /// A campaign keeps the harvest of its season for the pre-orders (off the marketplace) from Upcoming until the
    /// Farmer opens it for ordinary sale, the campaign is cancelled or it is completed.
    /// </summary>
    public static bool HoldsStock(PreOrderCampaign campaign) =>
        campaign.StockReleasedAt is null && campaign.Status is Upcoming or Active or Closed or Fulfilling;

    /// <summary>Crop season stages that can still be sold in advance (BR-PRE-01).</summary>
    public static bool EligibleSeasonStatus(string status) =>
        status is "Planned" or "Planning" or "Planting" or "Growing";

    public static DateOnly VietnamToday(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);

    public static DateOnly StartDay(PreOrderCampaign campaign) => DateOnly.FromDateTime(campaign.StartDate);

    public static DateOnly CutOffDay(PreOrderCampaign campaign) => DateOnly.FromDateTime(campaign.EndDate);

    public static DateTime AsDateTime(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);

    /// <summary>Quantity still held by unpaid pre-orders whose payment deadline has not passed.</summary>
    public static decimal Held(PreOrderCampaign campaign, DateTime nowUtc) =>
        campaign.PreOrderReservations.Where(x => x.ReservationStatus is Reserved or "Pending" && x.ExpiresAt > nowUtc)
            .Sum(x => x.Quantity);

    /// <summary>Quantity the campaign can still accept: target − committed − held (BR-PRE-02).</summary>
    public static decimal Remaining(PreOrderCampaign campaign, DateTime nowUtc) =>
        Math.Max(0, campaign.TargetYield - campaign.CommittedYield - Held(campaign, nowUtc));

    /// <summary>
    /// Status as of today: an Upcoming campaign whose start day has come is Active; an Active campaign past its cut-off
    /// day or with its target committed is Closed (JOB-14 stores the same change).
    /// </summary>
    public static string EffectiveStatus(PreOrderCampaign campaign, DateOnly today)
    {
        var status = campaign.Status == Upcoming && StartDay(campaign) <= today ? Active : campaign.Status;
        if (status == Active && (CutOffDay(campaign) < today || campaign.CommittedYield >= campaign.TargetYield))
        {
            return Closed;
        }
        return status;
    }

    /// <summary>
    /// Field errors of the campaign terms (BR-PRE-01): name, positive price, target and per-customer maximum,
    /// maximum ≤ target, and start ≤ cut-off ≤ expected harvest ≤ delivery from ≤ delivery to. A start day in the past
    /// is refused for a campaign that is not yet selling.
    /// </summary>
    public static Dictionary<string, string[]> ValidateTerms(string? name, decimal price, decimal target,
        decimal maxPerCustomer, DateOnly start, DateOnly cutOff, DateOnly harvest, DateOnly deliveryFrom,
        DateOnly deliveryTo, DateOnly today, bool startLocked)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length is < 3 or > 255)
        {
            Add("campaignName", "Tên chiến dịch gồm 3–255 ký tự.");
        }
        if (price <= 0 || price > 1_000_000_000 || price != decimal.Round(price, 0))
        {
            Add("preOrderPrice", "Giá đặt trước phải là số nguyên dương (VND).");
        }
        if (target <= 0 || target != decimal.Round(target, 3))
        {
            Add("targetQuantity", "Sản lượng mục tiêu phải lớn hơn 0 (tối đa 3 chữ số thập phân).");
        }
        if (maxPerCustomer <= 0 || maxPerCustomer != decimal.Round(maxPerCustomer, 3))
        {
            Add("maxPerCustomer", "Số lượng tối đa mỗi khách phải lớn hơn 0.");
        }
        else if (target > 0 && maxPerCustomer > target)
        {
            Add("maxPerCustomer", "Số lượng tối đa mỗi khách không được vượt sản lượng mục tiêu.");
        }
        const string msg199 = "MSG199: Kiểm tra lại các ngày: bắt đầu ≤ hạn chót đặt ≤ dự kiến thu hoạch ≤ giao từ ≤ giao đến.";
        if (!startLocked && start < today)
        {
            Add("startDate", "MSG199: Ngày bắt đầu không được ở quá khứ.");
        }
        if (start > cutOff)
        {
            Add("cutOffDate", msg199);
        }
        if (cutOff > harvest)
        {
            Add("cutOffDate", msg199);
        }
        if (deliveryFrom < harvest)
        {
            Add("deliveryFrom", msg199);
        }
        if (deliveryFrom > deliveryTo)
        {
            Add("deliveryTo", msg199);
        }
        else if (WindowDays(deliveryFrom, deliveryTo) > DeliveryWindowMaxDays)
        {
            Add("deliveryTo", $"Khung giao tối đa {DeliveryWindowMaxDays} ngày (ví dụ 08/12 – 10/12).");
        }
        return errors;
    }

    /// <summary>BR-PRE-01: the pre-order price may not be above the current retail price.</summary>
    public static bool PriceAboveRetail(decimal preOrderPrice, decimal retailPrice) =>
        retailPrice > 0 && preOrderPrice > retailPrice;

    /// <summary>Screen warning only (not a rule): a price below half the retail price is probably a typing mistake.</summary>
    public static bool PriceUnusuallyLow(decimal preOrderPrice, decimal retailPrice) =>
        retailPrice > 0 && preOrderPrice > 0 && preOrderPrice < retailPrice / 2;

    /// <summary>
    /// Refund percent of the goods value when the customer cancels while Awaiting Harvest (BR-PRE-05): 100% when the
    /// campaign was cancelled, when the delivery was rescheduled after the pre-order was placed, when the pre-order is
    /// late (after the delivery-to day), or before the cut-off day ends; otherwise 90%.
    /// </summary>
    public static int RefundPercent(PreOrderCampaign campaign, DateTime orderDateUtc, DateOnly today)
    {
        if (campaign.Status == Cancelled
            || campaign.RescheduledAt is DateTime rescheduled && rescheduled > orderDateUtc
            || IsLate(campaign, today)
            || today <= CutOffDay(campaign))
        {
            return 100;
        }
        return 90;
    }

    /// <summary>
    /// Amount refunded for a cancelled pre-order: the refunded share of the goods plus the whole delivery fee (the
    /// goods were not dispatched), and the share kept as compensation for the Farmer.
    /// </summary>
    public static (decimal Refund, decimal Compensation) RefundAmounts(Order order, int percent)
    {
        var goods = order.TotalAmount;
        var refundedGoods = percent >= 100 ? goods : RetailPricing.Money(goods * percent / 100m);
        var refund = Math.Min(order.FinalAmount, refundedGoods + order.DeliveryFee);
        return (refund, goods - refundedGoods);
    }
}
