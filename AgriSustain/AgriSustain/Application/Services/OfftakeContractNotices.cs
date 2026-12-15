using System.Globalization;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

internal static class OfftakeContractNotices
{
    private static readonly CultureInfo Vietnam = CultureInfo.GetCultureInfo("vi-VN");

    public static IEnumerable<Notification> Create(
        B2bcontract contract, IEnumerable<long> recipients, string code,
        string eventKey, DateTime now, string? reason = null)
    {
        var detail = code switch
        {
            "MSG-OC-08" => contract.DepositAmount.ToString("N0", Vietnam) + " đ.",
            "MSG152" or "MSG-OC-10" when contract.DepositDueAtUtc is { } deadline =>
                "Hạn cọc: " + deadline.AddHours(7).AddSeconds(-1).ToString("dd/MM/yyyy HH:mm", Vietnam) + ".",
            _ => "",
        };
        var content = string.Join(" ", new[]
        {
            $"Hợp đồng {contract.ContractNumber}, phiên bản {contract.CurrentVersionNo}.",
            code switch
            {
                "MSG158" => OfftakeDisputeMessages.Referred,
                "MSG-CS-10" => OfftakeDisputeMessages.DecisionNotice,
                "MSG-OC-14" => OfftakeWorkflowMessages.RefundReady,
                "MSG-OC-15" => OfftakeWorkflowMessages.DepositReturned,
                "MSG-OC-16" => OfftakeWorkflowMessages.ScheduleDecision,
                "MSG-OC-17" => OfftakeWorkflowMessages.EvidenceRequested,
                "MSG-OC-18" => OfftakeWorkflowMessages.EvidenceReceived,
                "MSG-OC-19" => OfftakeWorkflowMessages.AccountRequired,
                "MSG-OC-20" => OfftakeWorkflowMessages.Refunded,
                "MSG-OC-25" => OfftakeWorkflowMessages.TerminationWithdrawn,
                "MSG-OC-SHORTAGE-DECISION" => "Doanh nghiệp đã quyết định đề nghị chốt giao thiếu.",
                "MSG-OC-30" => OfftakeWorkflowMessages.BuyerCancelled,
                "MSG-OC-31" => OfftakeWorkflowMessages.FarmerPayoutReady,
                "MSG-OC-34" => OfftakeWorkflowMessages.InspectionOverdue,
                "MSG-OC-35" => OfftakeWorkflowMessages.RescheduleAutoRejected,
                "MSG-OC-36" => OfftakeWorkflowMessages.ShortageAutoRejected,
                "MSG-OC-37" => OfftakeWorkflowMessages.BilateralDisputeExpired,
                "MSG-CS-12" => OfftakeDisputeMessages.SupportDecisionSlaOverdue,
                "MSG-OC-38" => OfftakeWorkflowMessages.FinalInvoiceOverdue,
                "MSG-OC-39" => OfftakeWorkflowMessages.RefundAccountReminder,
                "MSG-OC-40" => OfftakeWorkflowMessages.FinanceRefundSlaOverdue,
                _ => FarmerBusinessMessages.Text(code),
            },
            detail,
            reason?.Trim(),
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        foreach (var recipient in recipients.Where(id => id > 0).Distinct())
        {
            foreach (var channel in new[] { "InApp", "Email" })
            {
                yield return new Notification
                {
                    UserId = recipient,
                    Title = $"Cập nhật hợp đồng bao tiêu {contract.ContractNumber}",
                    Content = content,
                    NotificationType = "FarmerOfftakeContract",
                    DeliveryChannel = channel,
                    DeliveryStatus = channel == "Email" ? "Pending" : "Sent",
                    SentAt = now,
                    RelatedRecordType = "B2BContract",
                    RelatedRecordId = contract.B2bcontractId,
                    PayloadJson = JsonSerializer.Serialize(new { EventKey = eventKey }),
                };
            }
        }
    }
}
