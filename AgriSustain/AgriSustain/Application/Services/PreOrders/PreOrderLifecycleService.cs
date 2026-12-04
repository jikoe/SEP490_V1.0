using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services.PreOrders;

/// <summary>
/// JOB-14 Pre-Order Campaign Lifecycle: Upcoming campaigns whose start day has come become Active; Active campaigns
/// past their cut-off day or with the target committed become Closed. Each change is audited and the Farmer is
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
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed;
    }
}
