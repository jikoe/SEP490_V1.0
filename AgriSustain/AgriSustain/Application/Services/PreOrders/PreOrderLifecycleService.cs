using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// JOB-14 Pre-Order Campaign Lifecycle: Upcoming campaigns whose start day has come become Active; Active campaigns
/// past their cut-off day or with the target committed become Closed; Fulfilling campaigns whose pre-orders have all
/// finished become Completed (opening any harvest still kept for them for ordinary sale). JOB-15 (late pre-orders: reminders, notices and settlement) runs in the same pass. Each change is audited and the Farmer is
/// notified in-system. A campaign already changed is not changed twice.
/// </summary>
public sealed class PreOrderLifecycleService(IPreOrderRepository repository, IUseCaseUnitOfWork unitOfWork,
    TimeProvider clock, IOrderFeeService? fees = null)
{
    /// <returns>Number of campaigns whose status changed.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = PreOrderRules.VietnamToday(clock.GetUtcNow());
        var changed = 0;
        foreach (var campaign in await repository.OpenCampaignsAsync(cancellationToken))
        {
            var status = PreOrderRules.EffectiveStatus(campaign, today);
            if (status == campaign.Status)
            {
                continue;
            }
            var old = campaign.Status;
            campaign.Status = status;
            campaign.UpdatedAt = now;
            changed++;
            repository.AddAudit(new AuditLog
            {
                EntityType = "PreOrderCampaign", EntityId = campaign.PreOrderCampaignId,
                Action = "PreOrderCampaignLifecycle", OldValue = old, NewValue = status, OccurredAt = now,
                Reason = status == PreOrderRules.Active ? "Start date reached" : "Cut-off date passed or target reached"
            });
            repository.AddNotification(new Notification
            {
                UserId = campaign.Product.FarmerProfile.UserId,
                Title = status == PreOrderRules.Active ? "Chiến dịch đặt trước đã mở" : "Chiến dịch đặt trước đã đóng",
                Content = status == PreOrderRules.Active
                    ? $"Chiến dịch {campaign.CampaignName} bắt đầu nhận đặt trước."
                    : $"Chiến dịch {campaign.CampaignName} đã đóng nhận đặt trước mới ({campaign.CommittedYield:0.###}/{campaign.TargetYield:0.###} {campaign.Product.Unit} đã được đặt).",
                NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
                SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
                PayloadJson = $"preorder-lifecycle:{campaign.PreOrderCampaignId}:{status}"
            });
        }
        changed += await CompleteFulfilledAsync(now, cancellationToken);
        await NotifyLateAsync(today, now, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed;
    }

    /// <summary>Seller-order statuses that are still moving; a Fulfilling campaign with none of them is Completed.</summary>
    private static readonly string[] OpenStatuses =
    [
        "PendingPayment", PreOrderRules.AwaitingHarvest, "Pending", "Confirmed", "Preparing", "ReadyToShip", "Ready",
        "Shipping", "InTransit"
    ];

    private async Task<int> CompleteFulfilledAsync(DateTime now, CancellationToken cancellationToken)
    {
        var changed = 0;
        foreach (var (campaign, statuses) in await repository.FulfillingCampaignsAsync(cancellationToken))
        {
            if (statuses.Any(OpenStatuses.Contains))
            {
                continue;
            }
            campaign.Status = PreOrderRules.Completed;
            campaign.UpdatedAt = now;
            // Every pre-order is finished: what is still kept for them goes on sale if the Farmer has not opened it.
            await PreOrderStockHold.ReleaseAsync(repository, campaign, now, cancellationToken);
            changed++;
            repository.AddAudit(new AuditLog
            {
                EntityType = "PreOrderCampaign", EntityId = campaign.PreOrderCampaignId,
                Action = "PreOrderCampaignLifecycle", OldValue = PreOrderRules.Fulfilling,
                NewValue = PreOrderRules.Completed, OccurredAt = now, Reason = "All pre-orders finished"
            });
        }
        return changed;
    }

    /// <summary>
    /// JOB-15 late pre-orders (BR-PRE-07..08):
    /// on Giao đến the Farmer is reminded once per campaign that pre-orders still wait;
    /// from the next day each waiting pre-order is late: the customer (in-system and by email) and the Farmer are told
    /// once, the customer may cancel (100%) or take the part kept;
    /// a late-delivery proposal not answered within 24 hours, a promised day passed, or Giao đến + 3 passed settles
    /// the pre-order: the part kept ships (shortfall refunded 100%), or it is cancelled with a 100% refund when nothing
    /// was kept.
    /// </summary>
    private async Task NotifyLateAsync(DateOnly today, DateTime now, CancellationToken cancellationToken)
    {
        var due = await repository.DueTodayPreOrdersAsync(today, cancellationToken);
        var dueCampaigns = due.Select(Campaign).Where(x => x is not null).Select(x => x!)
            .DistinctBy(x => x.PreOrderCampaignId).ToList();
        var sentDue = await repository.SentNoticeKeysAsync(
            dueCampaigns.Select(x => $"preorder-lastday:{x.PreOrderCampaignId}:{today:yyyyMMdd}").ToList(), cancellationToken);
        foreach (var campaign in dueCampaigns.Where(x => !sentDue.Contains($"preorder-lastday:{x.PreOrderCampaignId}:{today:yyyyMMdd}")))
        {
            var waiting = due.Count(x => Campaign(x)?.PreOrderCampaignId == campaign.PreOrderCampaignId);
            repository.AddNotification(new Notification
            {
                UserId = campaign.Product.FarmerProfile.UserId, Title = "Hôm nay là ngày cuối khung giao đặt trước",
                Content = $"Chiến dịch {campaign.CampaignName} còn {waiting} đơn đặt trước chưa được phân bổ đủ hàng. "
                    + $"Hôm nay ({today:dd/MM/yyyy}) là ngày cuối khung giao; từ ngày mai các đơn này bị tính là giao trễ và khách được quyền hủy hoàn 100%.",
                NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
                SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
                PayloadJson = $"preorder-lastday:{campaign.PreOrderCampaignId}:{today:yyyyMMdd}"
            });
        }

        var late = await repository.LatePreOrdersAsync(today, cancellationToken);
        if (late.Count == 0)
        {
            return;
        }
        var sent = await repository.SentNoticeKeysAsync(
            late.Select(x => $"preorder-late:{x.OrderId}:InApp").ToList(), cancellationToken);
        foreach (var order in late)
        {
            var campaign = Campaign(order);
            if (campaign?.DeliveryTo is null)
            {
                continue;
            }
            var item = PreOrderProposal.Item(order);
            var reservation = item.PreOrderReservation!;
            var unanswered = reservation.ProposalDecision == PreOrderRules.ProposalPending
                && reservation.ProposedAt is not null && now > PreOrderProposal.ReplyBy(reservation);
            var promisedPassed = reservation.ProposalDecision == PreOrderRules.ProposalWait
                && reservation.ProposedDeliveryDate < today;
            var hardPassed = PreOrderRules.HardDeadline(campaign) < today;
            if (unanswered || promisedPassed || hardPassed)
            {
                await SettleAsync(order, item, campaign, now,
                    unanswered ? "khách không trả lời đề xuất giao muộn trong 24 giờ"
                        : promisedPassed ? "đã quá ngày hẹn giao đủ" : "đã quá hạn cuối giao hàng",
                    cancellationToken);
                continue;
            }
            if (sent.Contains($"preorder-late:{order.OrderId}:InApp"))
            {
                continue;
            }
            foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đang trễ",
                         PreOrderProposal.LateText(order, item, campaign), "PreOrder", order.OrderId, now,
                         $"preorder-late:{order.OrderId}"))
            {
                repository.AddNotification(notice);
            }
            repository.AddNotification(new Notification
            {
                UserId = campaign.Product.FarmerProfile.UserId, Title = "Đơn đặt trước đang trễ",
                Content = $"Đơn đặt trước {order.OrderCode} của chiến dịch {campaign.CampaignName} đã quá khung giao "
                    + $"({PreOrderAllocation.Allocated(item):0.###}/{item.Quantity:0.###} {item.UnitSnapshot} đã giữ). "
                    + $"Hãy phân bổ, gửi đề xuất giao muộn (hẹn đến {PreOrderRules.HardDeadline(campaign):dd/MM/yyyy}) hoặc dùng lô cuối. "
                    + $"Hết ngày {PreOrderRules.HardDeadline(campaign):dd/MM/yyyy}, hệ thống tự giao phần đã giữ (hoàn phần thiếu) hoặc hủy và hoàn 100% nếu chưa giữ gì.",
                NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
                SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
                PayloadJson = $"preorder-late-farmer:{order.OrderId}"
            });
        }
    }

    /// <summary>Ships the part kept (shortfall refunded 100%) or, with nothing kept, cancels with a 100% refund.</summary>
    private async Task SettleAsync(Order order, OrderItem item, PreOrderCampaign campaign, DateTime now, string why,
        CancellationToken cancellationToken)
    {
        var reservation = item.PreOrderReservation!;
        var farmerUserId = campaign.Product.FarmerProfile.UserId;
        var unit = item.UnitSnapshot;
        var kept = PreOrderAllocation.Allocated(item);
        var ordered = item.Quantity;
        var account = await repository.RefundAccountAsync(order.BuyerUserId, cancellationToken);
        var old = reservation.ProposalDecision ?? "Late";
        string content;
        if (kept > 0)
        {
            var refund = PreOrderProposal.ServeKept(order, item, account, farmerUserId, now,
                $"Đơn đặt trước trễ ({why}): giao phần đã có, hoàn tiền phần thiếu");
            reservation.ProposalDecision = PreOrderRules.ProposalPartial;
            content = $"Rất xin lỗi bạn: đơn đặt trước {order.OrderCode} {why}, nên đơn được giao {kept:0.###}/{ordered:0.###} {unit} "
                + $"đã có và hoàn {PreOrderRules.Vnd(refund)} phần thiếu (100%).";
        }
        else
        {
            PreOrderCancellation.Cancel(order, order.FinalAmount, $"Đơn đặt trước trễ ({why}), hoàn 100%",
                "preorder-late-cancel", farmerUserId, account, now);
            if (fees is not null)
            {
                foreach (var seller in order.SellerOrders)
                {
                    await fees.ReverseCancelledAsync(seller.SellerOrderId, cancellationToken);
                }
            }
            reservation.ProposalDecision = PreOrderRules.ProposalCancel;
            content = $"Rất xin lỗi bạn: đơn đặt trước {order.OrderCode} {why} mà nông trại chưa có hàng, "
                + $"nên đơn đã được hủy và hoàn {PreOrderRules.Vnd(order.FinalAmount)} (100%, gồm phí giao).";
        }
        reservation.ProposalDecidedAt = now;
        foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đã được xử lý do giao trễ",
                     content, "PreOrder", order.OrderId, now, $"preorder-late-settle:{order.OrderId}"))
        {
            repository.AddNotification(notice);
        }
        repository.AddNotification(new Notification
        {
            UserId = farmerUserId, Title = "Đơn đặt trước trễ đã được hệ thống xử lý",
            Content = $"Đơn {order.OrderCode} {why}: "
                + (kept > 0 ? $"giao {kept:0.###} {unit} đã giữ (đã sang Xử lý đơn hàng – Sẵn sàng giao), phần thiếu được hoàn cho khách."
                    : "chưa giữ hàng nên đơn đã bị hủy và hoàn 100% cho khách."),
            NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
            SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
            PayloadJson = $"preorder-late-settle-farmer:{order.OrderId}"
        });
        repository.AddAudit(new AuditLog
        {
            EntityType = "Order", EntityId = order.OrderId, Action = "PreOrderLateSettle", OldValue = old,
            NewValue = reservation.ProposalDecision, OccurredAt = now, Reason = why
        });
    }

    private static PreOrderCampaign? Campaign(Order order) =>
        order.SellerOrders.SelectMany(x => x.OrderItems).Select(x => x.PreOrderReservation?.PreOrderCampaign)
            .FirstOrDefault(x => x is not null);
}
