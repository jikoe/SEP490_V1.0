using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// JOB-14 Pre-Order Campaign Lifecycle: Upcoming campaigns whose start day has come become Active; Active campaigns
/// past their cut-off day or with the target committed become Closed; Fulfilling campaigns whose pre-orders have all
/// finished become Completed (opening any harvest still kept for them for ordinary sale). JOB-15 (late pre-order notice) runs in the same pass. Each change is audited and the Farmer is
/// notified in-system. A campaign already changed is not changed twice.
/// </summary>
public sealed class PreOrderLifecycleService(IPreOrderRepository repository, IUseCaseUnitOfWork unitOfWork,
    TimeProvider clock)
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
    /// JOB-15: once per pre-order, when it is still Awaiting Harvest after the delivery-to day, the customer is told
    /// (in-system and by email) that it is late and may cancel with a full refund from 7 days after that day
    /// (BR-PRE-05); the Farmer is told in-system.
    /// </summary>
    private async Task NotifyLateAsync(DateOnly today, DateTime now, CancellationToken cancellationToken)
    {
        var late = await repository.LatePreOrdersAsync(today, cancellationToken);
        if (late.Count == 0)
        {
            return;
        }
        var sent = await repository.SentNoticeKeysAsync(
            late.Select(x => $"preorder-late:{x.OrderId}:InApp").ToList(), cancellationToken);
        foreach (var order in late.Where(x => !sent.Contains($"preorder-late:{x.OrderId}:InApp")))
        {
            var campaign = order.SellerOrders.SelectMany(x => x.OrderItems)
                .Select(x => x.PreOrderReservation?.PreOrderCampaign).FirstOrDefault(x => x is not null);
            if (campaign?.DeliveryTo is not DateOnly deliveryTo)
            {
                continue;
            }
            var content = $"Đơn đặt trước {order.OrderCode} đang trễ so với khung giao dự kiến (đến {deliveryTo:dd/MM/yyyy}). "
                + $"Từ ngày {deliveryTo.AddDays(8):dd/MM/yyyy}, nếu đơn vẫn chưa được giao, bạn có thể hủy để được hoàn 100%.";
            foreach (var notice in PreOrderCancellation.Notices(order.BuyerUserId, "Đơn đặt trước đang trễ", content,
                         "Order", order.OrderId, now, $"preorder-late:{order.OrderId}"))
            {
                repository.AddNotification(notice);
            }
            repository.AddNotification(new Notification
            {
                UserId = campaign.Product.FarmerProfile.UserId, Title = "Đơn đặt trước đang trễ",
                Content = $"Đơn đặt trước {order.OrderCode} của chiến dịch {campaign.CampaignName} đã quá khung giao. "
                    + "Hãy phân bổ hàng thu hoạch hoặc liên hệ khách hàng.",
                NotificationType = PreOrderCancellation.InAppType, DeliveryChannel = "InApp", DeliveryStatus = "Sent",
                SentAt = now, RelatedRecordType = "PreOrderCampaign", RelatedRecordId = campaign.PreOrderCampaignId,
                PayloadJson = $"preorder-late-farmer:{order.OrderId}"
            });
        }
    }
}
