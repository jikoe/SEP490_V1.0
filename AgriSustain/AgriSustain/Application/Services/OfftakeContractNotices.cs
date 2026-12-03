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
            FarmerBusinessMessages.Text(code),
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
