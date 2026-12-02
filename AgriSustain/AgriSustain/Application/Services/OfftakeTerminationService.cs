using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class OfftakeTerminationService(IOfftakeTerminationRepository repository, IUseCaseUnitOfWork work,
    IActorContext actor, IFarmerComplaintFiles files, TimeProvider clock, IPersistenceErrorClassifier errors)
{
    public async Task<Result> ApplyAsync(long id, bool farmer, TerminationCommand input, CancellationToken ct)
    {
        const string changed = "Yêu cầu đã thay đổi. Vui lòng tải lại hợp đồng.";
        try
        {
            await using var tx = await work.BeginAsync(ct);
            var contract = await repository.ForTerminationAsync(actor.UserId, id, farmer, ct);
            if (contract is null) return Result.Fail("Không tìm thấy hợp đồng.", 404);
            var previous = contract.ContractTerminationRequest;
            if (previous?.ContractTerminationRequestId != input.RequestId) return Result.Fail(changed, 409);
            if (contract.Status is not ("Active" or "AwaitingDeposit"))
                return Result.Fail("Hợp đồng phải đang thực hiện hoặc chờ đặt cọc.", 409);
            var now = clock.GetUtcNow().UtcDateTime;
            var partner = farmer ? contract.WholesaleBuyerProfile.UserId : contract.FarmerProfile.UserId;
            string message;
            if (input.Action is "Mutual" or "Breach")
            {
                if (previous?.RequestStatus is "Pending" or "PendingReview") return Result.Fail(changed, 409);
                if (!OfftakeContractRules.Text(input.Reason, 1000)) return Result.Fail("Vui lòng nhập lý do (tối đa 1000 ký tự).");
                bool mutual = input.Action == "Mutual";
                if (mutual && (!OfftakeContractRules.Text(input.SettlementTerms, 2000)
                    || input.RefundAmount is null or < 0 or > 9999999999999999m || input.RefundAmount != decimal.Truncate(input.RefundAmount.Value)))
                    return Result.Fail("Cần phương án quyết toán và số tiền hoàn cho bên mua (VND).");
                if (mutual && input.RefundAmount > Receipts(contract).Sum(x => x.Available))
                    return Result.Fail("Số tiền hoàn vượt quá tiền đã thu còn có thể hoàn.");
                if (!mutual && (string.IsNullOrWhiteSpace(input.EvidenceUrl) || input.EvidenceUrl.Length > 500
                    || !await files.IsValidOwnedAsync(actor.UserId, input.EvidenceUrl, ct)))
                    return Result.Fail("Vui lòng tải bằng chứng vi phạm hợp lệ.");
                contract.TerminationRequests.Add(new ContractTerminationRequest {
                    RequestedByUserId = actor.UserId, RequestedAt = now, RequestKind = input.Action,
                    RequestStatus = "Pending", Reason = input.Reason!.Trim(), EvidenceUrl = mutual ? null : input.EvidenceUrl,
                    SettlementTerms = mutual ? input.SettlementTerms!.Trim() : null, SettlementAmount = mutual ? input.RefundAmount : null
                });
                message = mutual ? "Đề nghị chấm dứt đang chờ bên còn lại phản hồi." : "Yêu cầu chấm dứt do vi phạm đang chờ Customer Support xét.";
                if (!mutual)
                    foreach (var reviewer in await repository.OfftakeReviewersAsync(ct)) Notify(contract, reviewer, message, now);
            }
            else if (input.Action is "Accept" or "Decline")
            {
                if (previous is not { RequestKind: "Mutual", RequestStatus: "Pending" }
                    || previous.RequestedByUserId != partner || previous.RequestedByUserId == actor.UserId)
                    return Result.Fail("Chỉ bên nhận đề nghị thỏa thuận mới được phản hồi.", 409);
                bool accept = input.Action == "Accept";
                if (accept)
                {
                    var remaining = previous.SettlementAmount!.Value;
                    var payments = Receipts(contract).ToList();
                    if (remaining > payments.Sum(x => x.Available)) return Result.Fail("Số dư hoàn đã thay đổi. Hai bên cần thỏa thuận lại.", 409);
                    foreach (var (payment, available) in payments)
                    {
                        if (remaining == 0) break;
                        var amount = Math.Min(remaining, available);
                        previous.RefundTransactions.Add(new RefundTransaction {
                            PaymentTransaction = payment, Amount = amount, ProcessedByUserId = actor.UserId,
                            Reason = "Hoàn theo thỏa thuận chấm dứt " + contract.ContractNumber,
                            RefundStatus = RefundTransaction.StatusPending, RefundCode = $"RF-{Guid.NewGuid():N}",
                            RequestKey = $"termination:{previous.ContractTerminationRequestId}:{payment.PaymentTransactionId}"
                        });
                        remaining -= amount;
                    }
                    contract.Status = "Terminated";
                }
                previous.RequestStatus = accept ? "Approved" : "Rejected";
                previous.ResolvedAt = now;
                message = accept ? "Hai bên đã thỏa thuận chấm dứt hợp đồng." : "Đề nghị chấm dứt bị từ chối. Hợp đồng tiếp tục thực hiện.";
            }
            else return Result.Fail("Thao tác không hợp lệ.");
            Notify(contract, partner, message, now);
            await work.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result.Ok(message);
        }
        catch (Exception e) when (errors.IsConflict(e)) { return Result.Fail(changed, 409); }
    }

    private static IEnumerable<(PaymentTransaction Payment, decimal Available)> Receipts(B2bcontract contract) =>
        contract.PaymentTransactions.Where(p => p.PaidAt.HasValue && OfftakeContractRules.Verified(p.PaymentStatus))
            .OrderBy(p => p.PaymentTransactionId)
            .Select(p => (Payment: p, Available: p.Amount - p.RefundTransactions.Where(r => r.ReservesPayment).Sum(r => r.Amount)))
            .Where(x => x.Available > 0);

    private void Notify(B2bcontract contract, long user, string message, DateTime now) =>
        repository.AddNotification(new Notification { UserId = user, Title = $"Chấm dứt hợp đồng {contract.ContractNumber}",
            Content = message, RelatedRecordId = contract.B2bcontractId, RelatedRecordType = "B2BContract",
            NotificationType = "OfftakeTermination", DeliveryChannel = "InApp", DeliveryStatus = "Sent", SentAt = now });
}
