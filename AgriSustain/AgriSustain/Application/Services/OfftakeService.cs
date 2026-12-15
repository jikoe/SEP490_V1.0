using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Application.Validators;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class OfftakeService(IOfftakeRepository repository, IUseCaseUnitOfWork unitOfWork,
    IActorContext actor, IPersistenceErrorClassifier errors, TimeProvider clock,
    AccountNotificationSettings support, FarmerOfftakeContractService? completion = null) : IOfftakeService
{
    public const string ProposalNotificationType = "OfftakeProposalSubmitted";
    private const string InvalidProposal = "MSG48 – Vui lòng kiểm tra thông tin đề xuất.";
    private const string IncompleteArticles = "Vui lòng nhập tiêu đề và nội dung cho từng điều khoản.";
    private const string Ineligible = "Hồ sơ doanh nghiệp phải được duyệt để gửi đề xuất.";
    private const string Unavailable = "MSG54 – Hồ sơ hợp đồng hoặc đơn hàng không còn khả dụng.";
    private const string Confirmed = "Confirmed";
    private const string Buyer = "WholesaleBuyer";
    private const string DraftConflict = "MSG122 – Bản nháp đã thay đổi hoặc không còn chỉnh sửa được.";
    private const string DepositRateOutOfRange = "Mức cọc phải từ 10% đến 80% tổng giá trị hàng hóa. Hãy đề nghị nông dân xem lại mức cọc.";
    private const string ShippedAfterExpiry = "Lô giao được gửi sau ngày hết hiệu lực hợp đồng nên không thể kiểm nhận. Hai bên cần thỏa thuận gia hạn trước.";
    private const string RevisionConflict = "MSG122 – Yêu cầu sửa đổi đã thay đổi hoặc không còn chỉnh sửa được.";

    public async Task<Result<OfftakeCatalog>> CatalogAsync(string? keyword, int page, CancellationToken ct)
    {
        if (keyword?.Length > 100)
        {
            return Result<OfftakeCatalog>.Fail("Từ khóa tối đa 100 ký tự.");
        }
        if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is null)
        {
            return Result<OfftakeCatalog>.Fail(Ineligible, 403);
        }

        if (page is < 1 or > 1000)
            return Result<OfftakeCatalog>.Fail("Trang danh mục không hợp lệ.");

        const int pageSize = OfftakeCatalog.PageSize;
        var products = await repository.CatalogAsync(keyword?.Trim(), page, ct);
        return Result<OfftakeCatalog>.Ok(new(products.Take(pageSize).ToList(), support.SupportEmail,
            products.Count > pageSize && page < 1000));
    }

    public async Task<Result<OfftakeProposalReceipt>> ProposeAsync(
        OfftakeProposalRequest request, CancellationToken ct, bool draft = false)
    {
        request = request with { DepositAmount = 0 };
        if (!OfftakeProposalValidator.IsValid(request))
        {
            return Result<OfftakeProposalReceipt>.Fail(InvalidProposal);
        }

        var snapshot = Snapshot(request);
        var hash = Hash(snapshot);
        var code = "OFTC-" + Hash($"{actor.UserId}:{request.RequestId:N}")[..24];
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
            {
                return Result<OfftakeProposalReceipt>.Fail(Ineligible, 403);
            }
            var existing = await repository.FindSubmissionAsync(buyerId, code, ct);
            if (existing is not null)
            {
                return (draft ? existing.Status == "Draft" : existing.Status != "Draft")
                    && existing.ContractVersions.Any(x => x.VersionNo == 1
                        && (x.DocumentHash == hash || ReadSnapshot(x) is { DepositAmount: > 0 } saved
                            && x.DocumentHash == Hash(Snapshot(request with { DepositAmount = saved.DepositAmount }))))
                    ? Result<OfftakeProposalReceipt>.Ok(new(existing.B2bcontractId, code))
                    : Result<OfftakeProposalReceipt>.Fail("MSG49 – Đề xuất đã được gửi với nội dung khác.", 409);
            }

            if (OfftakeProposalValidator.ScheduleError(request, DateOnly.FromDateTime(now.AddHours(7))) is { } scheduleError)
            {
                return Result<OfftakeProposalReceipt>.Fail(scheduleError);
            }
            if (!draft && !FitsDepositWindow(request, now))
                return Result<OfftakeProposalReceipt>.Fail(OfftakeWorkflowMessages.DepositWindow);
            if (!OfftakeProposalValidator.HasCompleteArticles(request))
            {
                return Result<OfftakeProposalReceipt>.Fail(IncompleteArticles);
            }
            var product = await repository.FindProductAsync(request.FarmerId, request.ProductId, ct);
            if (product is null || !UsesProductUnit(product, request))
            {
                return Result<OfftakeProposalReceipt>.Fail(InvalidProposal);
            }

            if (ProductLimitError(product, request) is { } limitError)
                return Result<OfftakeProposalReceipt>.Fail(limitError);

            var contract = new B2bcontract
            {
                WholesaleBuyerProfileId = buyerId, FarmerProfileId = product.FarmerId,
                ContractNumber = code, CurrentVersionNo = 1, Status = "Draft",
                DigitalSignatureStatus = "Unsigned", DepositAmount = request.DepositAmount,
                PaymentTerms = request.PaymentTerms?.Trim(), ValidFrom = request.ValidFrom,
                ValidUntil = request.ValidUntil, CreatedAt = now
            };
            var version = AddProposalVersion(contract, request, product, snapshot, hash, now);
            repository.Add(contract);
            await unitOfWork.SaveChangesAsync(ct);
            if (!draft)
            {
                await SubmitAsync(contract, version, now, ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);

            return Result<OfftakeProposalReceipt>.Ok(new(contract.B2bcontractId, code),
                draft ? "Đã lưu bản nháp." : $"MSG34 – Đã gửi đề xuất tới {product.Farmer}.", 201);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result<OfftakeProposalReceipt>.Fail(
                "MSG49 – Chưa thể gửi đề xuất. Vui lòng thử lại.", 409);
        }
    }

    public async Task<Result<OfftakeDraft>> DraftAsync(long id, CancellationToken ct)
    {
        if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
        {
            return Result<OfftakeDraft>.Fail(Ineligible, 403);
        }
        var contract = await repository.FindManagedAsync(buyerId, id, ct);
        if (contract is null)
        {
            return Result<OfftakeDraft>.Fail(Unavailable, 404);
        }
        if (ProposalResponseExpired(contract))
            return Result<OfftakeDraft>.Fail(FarmerBusinessMessages.Text("MSG-OC-09"), 409);

        var revision = IsNegotiating(contract);
        var current = EditableVersion(contract, revision);
        var proposal = EditableProposal(contract, current, revision);
        if (current is null || proposal is null
            || revision && await repository.HasCommitmentsAsync(id, ct, editingRevision: true))
        {
            return Result<OfftakeDraft>.Fail(revision ? RevisionConflict : DraftConflict, 409);
        }
        var product = await repository.FindProductAsync(proposal.FarmerId, proposal.ProductId, ct);
        if (revision && product is null)
        {
            return Result<OfftakeDraft>.Fail("Sản phẩm trong hợp đồng không còn khả dụng để gửi lại.", 409);
        }
        return Result<OfftakeDraft>.Ok(new OfftakeDraft(contract.ContractNumber, current.VersionNo,
            contract.CreatedAt, proposal with { DepositAmount = current.FarmerProposedDeposit ?? 0 }, product)
        {
            IsRejected = contract.Status == "Rejected",
            RevisionReason = revision ? current.FeedbackReason : null,
            RevisionChanges = revision && contract.Status != "Rejected" ? OfftakeContractRules.SplitAmendment(current.TermsAndConditions).Changes
                ?? current.TermsAndConditions : null
        });
    }

    public async Task<Result<OfftakeProposalReceipt>> UpdateDraftAsync(long id, int version,
        OfftakeProposalRequest request, bool submit, CancellationToken ct)
    {
        request = request with { DepositAmount = 0 };
        if (!OfftakeProposalValidator.IsValid(request))
        {
            return Result<OfftakeProposalReceipt>.Fail(InvalidProposal);
        }
        var conflict = DraftConflict;
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
            {
                return Result<OfftakeProposalReceipt>.Fail(Ineligible, 403);
            }
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null)
            {
                return Result<OfftakeProposalReceipt>.Fail(Unavailable, 404);
            }


            var revision = IsNegotiating(contract);
            if (revision) conflict = RevisionConflict;
            var current = EditableVersion(contract, revision);
            var original = EditableProposal(contract, current, revision);
            if (ProposalResponseExpired(contract))
                return Result<OfftakeProposalReceipt>.Fail(FarmerBusinessMessages.Text("MSG-OC-09"), 409);
            var snapshot = Snapshot(request);
            var hash = Hash(snapshot);
            var receipt = new OfftakeProposalReceipt(id, contract.ContractNumber);
            if (submit && contract.Status == "PendingApproval"
                && contract.CurrentVersionNo - (long)version is 0 or 1
                && contract.ContractVersions.Any(v => v.VersionNo == contract.CurrentVersionNo
                    && v.DocumentHash == hash && v.ContractSignatures.Any(s =>
                        s.SignedByUserId == actor.UserId && s.ConfirmationStatus == Confirmed)))
            {
                return Result<OfftakeProposalReceipt>.Ok(receipt);
            }
            if (current is null || current.VersionNo != version || version == int.MaxValue
                || original?.RequestId != request.RequestId
                || revision && (!submit || original.FarmerId != request.FarmerId
                    || original.ProductId != request.ProductId)
                || await repository.HasCommitmentsAsync(id, ct, editingRevision: revision))
            {
                return Result<OfftakeProposalReceipt>.Fail(conflict, 409);
            }
            var now = clock.GetUtcNow().UtcDateTime;
            if (OfftakeProposalValidator.ScheduleError(request, DateOnly.FromDateTime(now.AddHours(7))) is { } scheduleError)
            {
                return Result<OfftakeProposalReceipt>.Fail(scheduleError);
            }
            if (!OfftakeProposalValidator.HasCompleteArticles(request))
            {
                return Result<OfftakeProposalReceipt>.Fail(IncompleteArticles);
            }
            if (submit && !FitsDepositWindow(request, now))
                return Result<OfftakeProposalReceipt>.Fail(OfftakeWorkflowMessages.DepositWindow);
            if (current.ContractLines.Count != 1 || current.ContractMilestones.Count != 1)
            {
                return Result<OfftakeProposalReceipt>.Fail(conflict, 409);
            }
            var product = await repository.FindProductAsync(request.FarmerId, request.ProductId, ct);
            if (product is null || !UsesProductUnit(product, request))
            {
                return Result<OfftakeProposalReceipt>.Fail(InvalidProposal);
            }

            if (ProductLimitError(product, request) is { } limitError)
                return Result<OfftakeProposalReceipt>.Fail(limitError);

            if (revision || current.DocumentHash != hash)
            {
                contract.FarmerProfileId = product.FarmerId;
                contract.PaymentTerms = request.PaymentTerms?.Trim();
                contract.DepositAmount = 0;
                contract.DepositDueAtUtc = null;
                contract.ValidFrom = request.ValidFrom;
                contract.ValidUntil = request.ValidUntil;
                contract.CurrentVersionNo = contract.ContractVersions.Max(v => v.VersionNo) + 1;
                if (revision && current.VersionStatus == "Pending")
                {
                    current.VersionStatus = "Withdrawn";
                }
                if (revision)
                {
                    current = AddProposalVersion(contract, request, product, snapshot, hash, now);
                }
                else
                {
                    current.VersionNo = contract.CurrentVersionNo;
                    current.TermsAndConditions = request.DeliveryTerms!.Trim();
                    current.LineSnapshotJson = snapshot;
                    current.DocumentHash = hash;
                    var line = current.ContractLines.Single();
                    line.ProductId = product.Id;
                    line.UnitSnapshot = product.Unit;
                    line.CommittedQuantity = request.Quantity;
                    line.AgreedPrice = request.UnitPrice;
                    line.CropSeasonId = null;
                    var milestone = current.ContractMilestones.Single();
                    milestone.DueDate = request.DeliveryDate;
                    milestone.DeliveryQuantity = request.Quantity;
                    milestone.Amount = OfftakeProposalValidator.Total(request);
                }
                await unitOfWork.SaveChangesAsync(ct);
            }
            if (submit)
            {
                await SubmitAsync(contract, current, now, ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Result<OfftakeProposalReceipt>.Ok(receipt,
                submit ? $"MSG34 – Đã gửi đề xuất tới {product.Farmer}." : "Đã lưu bản nháp.");
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result<OfftakeProposalReceipt>.Fail(conflict, 409);
        }
    }

    public async Task<Result> CloseRejectedAsync(long id, int version, CancellationToken ct)
    {
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(Ineligible, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result.Fail(Unavailable, 404);
            if (contract.CurrentVersionNo != version || contract.Status is not ("Rejected" or "Closed"))
                return Result.Fail("Chỉ được đóng phiên bản vừa bị từ chối.", 409);
            contract.Status = "Closed";
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Ok("Đã đóng đề xuất.");
        }
        catch (Exception ex) when (errors.IsConflict(ex)) { return Result.Fail(RevisionConflict, 409); }
    }

    /// <summary>
    /// UC-WB-05: only the owning WholesaleBuyer cancels a contract before it is activated. A draft is cancelled at
    /// once; a submitted contract needs a reason. In AwaitingDeposit any deposit already verified is queued for a
    /// refund to the buyer (UC-FIN-10); a credit arriving after the cancellation waits for reconciliation.
    /// </summary>
    public async Task<Result<OfftakeProposalReceipt>> CancelAsync(long id, string? reason, CancellationToken ct)
    {
        const string conflict = "Chỉ có thể hủy hợp đồng chưa kích hoạt và chưa nhận đủ tiền cọc.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
            {
                return Result<OfftakeProposalReceipt>.Fail(Ineligible, 403);
            }
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null)
            {
                return Result<OfftakeProposalReceipt>.Fail(Unavailable, 404);
            }
            var receipt = new OfftakeProposalReceipt(id, contract.ContractNumber);
            if (contract.Status == "Cancelled")
            {
                return Result<OfftakeProposalReceipt>.Ok(receipt, "Đã hủy hợp đồng.");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var awaitingDeposit = contract.Status == "AwaitingDeposit";
            if ((!awaitingDeposit && contract.Status != "Draft" && !OfftakeContractRules.AwaitingResponse(contract.Status))
                || OfftakeTermination.IsOpen(contract.ContractTerminationRequest)
                || (awaitingDeposit && OfftakeContractRules.DepositPaid(contract) >= contract.DepositAmount))
            {
                return Result<OfftakeProposalReceipt>.Fail(conflict, 409);
            }
            if (contract.Status != "Draft" && !OfftakeContractRules.Text(reason, 500))
            {
                return Result<OfftakeProposalReceipt>.Fail(OfftakeWorkflowMessages.CancelReason);
            }

            var refunds = new List<RefundTransaction>();
            if (awaitingDeposit)
            {
                contract.CancellationReason = "BuyerCancelled";
                if (OfftakeTermination.IsOpen(contract.ContractTerminationRequest))
                {
                    contract.ContractTerminationRequest!.RequestStatus = "Cancelled";
                    contract.ContractTerminationRequest.ResolvedAt = now;
                }
                refunds.AddRange(OfftakeTermination.QueueOverdueRefunds(contract, OfftakeWorkflowMessages.CancelRefund, now));
                foreach (var refund in refunds)
                {
                    refund.PaymentTransaction.RefundTransactions.Add(refund);
                }
            }
            if (contract.Status != "Draft")
            {
                var farmer = await repository.FarmerUserIdAsync(contract.FarmerProfileId, ct);
                foreach (var notice in OfftakeContractNotices.Create(contract, [farmer, actor.UserId],
                             "MSG-OC-30", $"withdrawal:{id}", now, reason))
                {
                    notice.Title = $"Đã hủy hợp đồng {contract.ContractNumber}";
                    if (notice.UserId == farmer && notice.DeliveryChannel == "InApp")
                        notice.NotificationType = "OfftakeWithdrawal";
                    repository.AddNotification(notice);
                }
            }
            if (refunds.Count > 0)
            {
                foreach (var notice in OfftakeContractNotices.Create(contract,
                             await repository.OfftakeFinanceUsersAsync(ct), "MSG-OC-14", $"cancel-refund:{id}", now)
                         .Concat(OfftakeContractNotices.Create(contract, [actor.UserId], "MSG-OC-19",
                             $"cancel-refund-account:{id}", now)))
                {
                    repository.AddNotification(notice);
                }
            }
            contract.Status = "Cancelled";
            contract.CancellationReason = "BuyerCancelled";
            foreach (var proposal in contract.ContractVersions.Where(v => v.VersionStatus == "Pending"))
                proposal.VersionStatus = "Withdrawn";
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result<OfftakeProposalReceipt>.Ok(receipt, refunds.Count > 0
                ? "Đã hủy hợp đồng. Phần tiền cọc đã xác minh được chuyển Finance hoàn về doanh nghiệp."
                : "Đã hủy hợp đồng.");
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result<OfftakeProposalReceipt>.Fail(conflict, 409);
        }
    }

    public async Task<Result> ConfirmFarmerDepositAsync(long id, int versionNo, CancellationToken ct)
    {
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG121"), 403);
            }
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null)
            {
                return Result.Fail(Unavailable, 404);
            }
            var version = contract.ContractVersions.SingleOrDefault(v => v.VersionNo == versionNo);
            var activeAmendment = contract.Status == "Active" && versionNo > contract.CurrentVersionNo;
            if ((!activeAmendment && contract.CurrentVersionNo != versionNo)
                || version is not { FarmerProposedDeposit: not null })
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG163"), 409);
            }
            if (version.VersionStatus == "Signed" && version.ContractSignatures.Any(
                s => s.SignedByUserId == actor.UserId && OfftakeContractRules.Confirmed(s)))
            {
                return Result.Ok(FarmerBusinessMessages.Text("MSG104"));
            }
            var now = clock.GetUtcNow().UtcDateTime;
            if (OfftakeContractRules.Expired(version, now))
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG-OC-09"), 409);
            }
            if ((contract.Status != "Negotiating" && !activeAmendment)
                || version.DepositReturnReason != null || version.VersionStatus != "Pending"
                || !version.ContractSignatures.Any(s => s.PartyRole == "Farmer"
                    && s.SignedByUserId == contract.FarmerProfile.UserId
                    && OfftakeContractRules.Confirmed(s)))
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG131"), 409);
            }
            if (activeAmendment && (OfftakeTermination.IsOpen(contract.ContractTerminationRequest)
                    || contract.PaymentTransactions.Any(p => OfftakeContractRules.Verified(p.PaymentStatus))
                    || contract.ContractMilestones.Any(m => m.DeliveredQuantity > 0 || m.PaidAmount > 0
                        || m.Invoices.Count > 0)))
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG130"), 409);
            }
            var amount = version.FarmerProposedDeposit.Value;
            if (!OfftakeContractRules.DepositRateAllowed(amount, OfftakeContractRules.GoodsValue(version.ContractLines)))
            {
                return Result.Fail(DepositRateOutOfRange, 409);
            }
            var due = amount > 0
                ? OfftakeContractRules.DepositDeadline(version, now, ReadSnapshot(version)?.DepositDays ?? 3)
                : null;
            if (amount > 0 && due is null)
            {
                return Result.Fail(OfftakeWorkflowMessages.DepositWindow, 409);
            }
            contract.DepositAmount = amount;
            contract.DepositDueAtUtc = due;
            if (amount > 0 && OfftakeContractRules.PrepareDeposit(contract, version, now) is null)
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG120"), 409);
            }
            RecordBuyerConfirmation(version, now);
            if (activeAmendment)
            {
                contract.ContractVersions.Single(v => v.VersionNo == contract.CurrentVersionNo)
                    .VersionStatus = "Superseded";
                contract.CurrentVersionNo = version.VersionNo;
            }
            version.VersionStatus = "Signed";
            contract.SignedDate = now;
            contract.DigitalSignatureStatus = "FullySigned";
            contract.Status = amount > 0 ? "AwaitingDeposit" : "Active";
            long[] recipients = [actor.UserId, contract.FarmerProfile.UserId];
            var code = amount > 0 ? "MSG152" : "MSG153";
            foreach (var notice in OfftakeContractNotices.Create(
                         contract, recipients, "MSG104", $"terms:{id}:{versionNo}", now)
                     .Concat(OfftakeContractNotices.Create(
                         contract, recipients, code, $"activation:{id}:{versionNo}:{code}", now)))
            {
                repository.AddNotification(notice);
            }
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Ok(FarmerBusinessMessages.Text(code));
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(FarmerBusinessMessages.Text("MSG122"), 409);
        }
    }

    public async Task<Result<PaymentQr>> RequestDepositAsync(long id, IPaymentQrProvider qrProvider, CancellationToken ct)
    {
        const string conflict = "Khoản đặt cọc chưa khả dụng. Vui lòng tải lại hợp đồng.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result<PaymentQr>.Fail(Ineligible, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result<PaymentQr>.Fail(Unavailable, 404);
            var version = contract.ContractVersions.SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo);
            if (contract.Status != "AwaitingDeposit" || version is not { VersionStatus: "Signed" }
                || contract.SignedDate is not DateTime signedAt
                || !version.ContractSignatures.Any(s => s.PartyRole == Buyer && OfftakeContractRules.Confirmed(s))
                || !version.ContractSignatures.Any(s => s.PartyRole == "Farmer" && OfftakeContractRules.Confirmed(s)))
                return Result<PaymentQr>.Fail(conflict, 409);

            if (contract.DepositDueAtUtc <= clock.GetUtcNow().UtcDateTime)
            {
                return Result<PaymentQr>.Fail(FarmerBusinessMessages.Text("MSG-OC-10"), 409);
            }
            var deposit = OfftakeContractRules.PrepareDeposit(contract, version, signedAt);
            var remaining = deposit is null ? 0 : deposit.Amount - deposit.PaidAmount;
            if (deposit is null || remaining <= 0) return Result<PaymentQr>.Fail(conflict, 409);
            var now = clock.GetUtcNow().UtcDateTime;
            var expires = deposit.DueDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc).AddHours(-7);
            if (now >= expires) return Result<PaymentQr>.Fail("Đã quá hạn đặt cọc.", 409);
            if (decimal.Truncate(remaining) != remaining)
                return Result<PaymentQr>.Fail("Số tiền đặt cọc phải là số nguyên VND. Vui lòng liên hệ tài chính.", 409);
            if (deposit.ContractMilestoneId == 0) await unitOfWork.SaveChangesAsync(ct);
            var qr = qrProvider.Create(ContractPaymentRules.Reference(deposit.ContractMilestoneId),
                remaining, now.AddMinutes(15) < expires ? now.AddMinutes(15) : expires);
            if (qr is null) return Result<PaymentQr>.Fail("Chưa cấu hình tài khoản nhận tiền đặt cọc.", 503);

            await transaction.CommitAsync(ct);
            return Result<PaymentQr>.Ok(qr);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result<PaymentQr>.Fail(conflict, 409);
        }
    }

    public async Task<Result<PaymentQr>> DeliveryPaymentAsync(long id, long milestoneId, IPaymentQrProvider qrProvider,
        CancellationToken ct)
    {
        if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
            return Result<PaymentQr>.Fail(Ineligible, 403);
        var contract = await repository.FindManagedAsync(buyerId, id, ct);
        if (contract is null) return Result<PaymentQr>.Fail(Unavailable, 404);
        var milestone = contract.ContractVersions.SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo)
            ?.ContractMilestones.SingleOrDefault(m => m.ContractMilestoneId == milestoneId);
        if (contract.Status is not ("Active" or "Terminated") || milestone is null || !milestone.Invoices.Any(i =>
                i.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal) && i.InvoiceStatus is ("Issued" or "PartiallyPaid")))
            return Result<PaymentQr>.Fail("Hóa đơn giao hàng chưa sẵn sàng thanh toán.", 409);
        var due = milestone.Amount - milestone.PaidAmount;
        if (due <= 0 || due != decimal.Truncate(due))
            return Result<PaymentQr>.Fail("Số tiền còn lại không thể thanh toán qua QR. Vui lòng liên hệ tài chính.", 409);
        var qr = qrProvider.Create(ContractPaymentRules.Reference(milestoneId), due, clock.GetUtcNow().UtcDateTime.AddMinutes(15));
        return qr is null ? Result<PaymentQr>.Fail("Chưa cấu hình tài khoản nhận tiền.", 503) : Result<PaymentQr>.Ok(qr);
    }

    public async Task<Result<OfftakeInspectionResult>> InspectAsync(long id, long shipmentId,
        OfftakeInspectionRequest input, IFarmerComplaintFiles files, CancellationToken ct)
    {
        if (input.Items is not { Count: >= 1 and <= 50 }
            || input.Items.Any(x => x is null || x.ItemId <= 0 || x.Accepted < 0 || x.Received < x.Accepted
                || decimal.Round(x.Received, 3) != x.Received || decimal.Round(x.Accepted, 3) != x.Accepted
                || x.Grade?.Trim().Length > 255)
            || input.Items.Select(x => x.ItemId).Distinct().Count() != input.Items.Count
            || input.Reason?.Length > 500 || input.Evidence?.Count > 5)
            return Result<OfftakeInspectionResult>.Fail("Thông tin kiểm nhận không hợp lệ.");

        const string conflict = "Lô giao đã được kiểm nhận hoặc hợp đồng chưa cho phép kiểm nhận.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result<OfftakeInspectionResult>.Fail(Ineligible, 403);
            if (await repository.FindManagedAsync(buyerId, id, ct) is null)
                return Result<OfftakeInspectionResult>.Fail(Unavailable, 404);
            var shipment = await repository.FindShipmentForInspectionAsync(buyerId, id, shipmentId, ct);
            if (shipment is null) return Result<OfftakeInspectionResult>.Fail(Unavailable, 404);
            var milestone = shipment.ContractMilestone!;
            var contract = milestone.ContractVersion.B2bcontract;
            var seller = shipment.SellerOrder;
            var items = shipment.ShipmentItems.ToDictionary(x => x.ShipmentItemId);
            if (contract.Status is not ("Active" or "Terminated") || contract.CurrentVersionNo != milestone.ContractVersion.VersionNo
                || !OfftakeContractRules.CanInspect(shipment))
                return Result<OfftakeInspectionResult>.Fail(conflict, 409);
            if (!OfftakeContractRules.ShippedWithinValidity(shipment, contract.ValidUntil))
                return Result<OfftakeInspectionResult>.Fail(ShippedAfterExpiry, 409);
            if (input.Items.Count != items.Count || input.Items.Any(x =>
                !items.TryGetValue(x.ItemId, out var item) || x.Received > item.ShippedQuantity))
                return Result<OfftakeInspectionResult>.Fail("Hãy kiểm nhận đủ các lô và nhập số lượng trong giới hạn đã giao.");

            if (seller.Shipments.Count > 1 && seller.DisputeTickets.Any(x => x.ShipmentId == null
                && x.DisputeReason == "ContractDeliveryDiscrepancy" && OfftakeContractRules.OpenDispute(x)))
                return Result<OfftakeInspectionResult>.Fail(OfftakeDisputeMessages.ReconcileFirst, 409);
            var existingDispute = seller.DisputeTickets.FirstOrDefault(x =>
                x.B2bcontractId == id && x.DisputeReason == "ContractDeliveryDiscrepancy"
                && (x.ShipmentId == shipmentId || x.ShipmentId == null)
                && OfftakeContractRules.OpenDispute(x));
            var reportedMismatch = !string.IsNullOrWhiteSpace(input.Reason)
                || input.Items.Any(x => x.Accepted < items[x.ItemId].ShippedQuantity);
            var mismatch = reportedMismatch || existingDispute != null;
            if (reportedMismatch)
            {
                if (!OfftakeContractRules.Text(input.Reason, 500) || input.Evidence is not { Count: > 0 }
                    || input.Evidence.Count > 5 || input.Evidence.Distinct().Count() != input.Evidence.Count)
                    return Result<OfftakeInspectionResult>.Fail("Vui lòng nhập lý do và đính kèm bằng chứng chênh lệch.");
                foreach (var url in input.Evidence)
                    if (string.IsNullOrWhiteSpace(url) || !await files.IsValidOwnedAsync(actor.UserId, url, ct))
                        return Result<OfftakeInspectionResult>.Fail("Tệp bằng chứng không hợp lệ.");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var line in input.Items)
            {
                var item = items[line.ItemId];
                item.ReceivedQuantity = line.Received;
                item.AcceptedQuantity = line.Accepted;
                item.QualityResult = string.IsNullOrWhiteSpace(line.Grade) ? null : line.Grade.Trim();
                item.ReconciliationStatus = mismatch ? "Disputed" : "Accepted";
                item.ReconciledAt = mismatch ? null : now;
            }
            shipment.ReceivedAt = now;
            shipment.DeliveredAt ??= now;
            shipment.ShipmentStatus = "Received";
            seller.ReceivedAt = now;
            seller.Status = "Received";
            seller.Order.OrderStatus = "Received";

            DisputeTicket? ticket = existingDispute;
            if (mismatch)
            {
                if (ticket is null)
                {
                    ticket = new DisputeTicket
                    {
                        B2bcontractId = id, ShipmentId = shipment.ShipmentId, SubmittedByUserId = actor.UserId, CreatedAt = now,
                        DisputeReason = "ContractDeliveryDiscrepancy",
                        Description = input.Reason!.Trim(), TicketStatus = "Open",
                    };
                    seller.DisputeTickets.Add(ticket);
                }

                ticket.ShipmentId = shipmentId;
                if (ticket.SupportReferredAt.HasValue && ticket.SupportReferredByUserId != actor.UserId)
                    ticket.SupportResponseAt ??= now;
                foreach (var url in input.Evidence ?? [])
                {
                    ticket.DisputeEvidences.Add(new DisputeEvidence
                    {
                        SubmittedByUserId = actor.UserId,
                        FileUrl = url,
                        Description = input.Reason?.Trim(),
                        SubmittedAt = now,
                    });
                }
            }
            else
            {
                var allowTolerance = input.SettleWithinTolerance && !OfftakeScheduleService.HasNegotiatedShortage(
                    await repository.DeliveryProposalHistoryAsync(id, ct), milestone.ContractMilestoneId);
                FinalizeInspection(milestone, input.Items.Sum(x => x.Accepted), now, allowTolerance);
            }

            var farmer = await repository.FarmerUserIdAsync(contract.FarmerProfileId, ct);
            if (mismatch)
            {
                foreach (var notice in OfftakeContractNotices.Create(contract, [farmer], "MSG-OC-27",
                    $"delivery-case:{id}:{shipmentId}", now))
                {
                    repository.AddNotification(notice);
                }
            }
            else
            {
                repository.AddNotification(new Notification
                {
                    UserId = farmer, Title = $"Kết quả kiểm nhận hợp đồng {contract.ContractNumber}",
                    Content = "Bên mua đã xác nhận lô giao đạt yêu cầu.",
                    NotificationType = "FarmerOfftakeContract", DeliveryChannel = "InApp", DeliveryStatus = "Sent",
                    RelatedRecordType = "B2BContract", RelatedRecordId = id, SentAt = now
                });
            }
            await unitOfWork.SaveChangesAsync(ct);
            if (!mismatch && completion is not null && contract.Status == "Active")
            {
                await completion.CompleteAfterPaymentAsync(farmer, id, actor.UserId, now, ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Result<OfftakeInspectionResult>.Ok(new(ticket?.DisputeTicketId),
                mismatch ? "Đã gửi chênh lệch cho nông dân phản hồi." : "Đã lưu kết quả kiểm nhận.");
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result<OfftakeInspectionResult>.Fail(conflict, 409);
        }
    }

    /// <summary>
    /// UC-WB-07: the buyer settles a DSP case by accepting the Farmer's proposed quantity for every disputed lot.
    /// There is no Customer Support escalation; an unsettled case stays open (and its milestone invoice on hold).
    /// </summary>
    public async Task<Result> DecideDiscrepancyAsync(long id, long shipmentId, long ticketId,
        OfftakeDiscrepancyDecision input, CancellationToken ct)
    {
        if (!input.Accept)
            return Result.Fail(OfftakeWorkflowMessages.SharedDeliveryOnly, 409);
        if (input.ReplyAt is null)
            return Result.Fail(OfftakeWorkflowMessages.Invalid);
        const string conflict = "Hồ sơ hoặc phản hồi đã thay đổi. Vui lòng tải lại.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(Ineligible, 403);
            if (await repository.FindManagedAsync(buyerId, id, ct) is null)
                return Result.Fail(Unavailable, 404);
            var shipment = await repository.FindShipmentForInspectionAsync(buyerId, id, shipmentId, ct);
            if (shipment is null) return Result.Fail(Unavailable, 404);
            var milestone = shipment.ContractMilestone!;
            var contract = milestone.ContractVersion.B2bcontract;
            var ticket = shipment.SellerOrder.DisputeTickets.SingleOrDefault(t => t.DisputeTicketId == ticketId
                && t.B2bcontractId == id && t.DisputeReason == "ContractDeliveryDiscrepancy"
                && (t.ShipmentId == shipmentId || t.ShipmentId == null && shipment.SellerOrder.Shipments.Count == 1));
            var disputed = shipment.ShipmentItems.Where(i => i.ReconciliationStatus == "Disputed").ToList();
            if (contract.Status is not ("Active" or "Terminated")
                || milestone.ContractVersion.VersionNo != contract.CurrentVersionNo
                || ticket is null || ticket.SupportReferredAt.HasValue || !OfftakeContractRules.OpenDispute(ticket) || disputed.Count == 0)
                return Result.Fail(conflict, 409);
            var now = clock.GetUtcNow().UtcDateTime;
            var recipients = new List<long> { await repository.FarmerUserIdAsync(contract.FarmerProfileId, ct) };
            var replies = await repository.DiscrepancyRepliesAsync(id, ticketId, ct);
            if (replies.FirstOrDefault()?.At != input.ReplyAt) return Result.Fail(conflict, 409);
            var byItem = replies.DistinctBy(r => r.ShipmentItemId).ToDictionary(r => r.ShipmentItemId);
            if (disputed.Any(i => byItem.TryGetValue(i.ShipmentItemId, out var proposed)
                && proposed.Quantity > i.ReceivedQuantity))
                return Result.Fail(OfftakeDisputeMessages.ProposalExceedsReceipt, 409);
            if (disputed.Any(i => !byItem.TryGetValue(i.ShipmentItemId, out var reply)
                || i.ReceivedQuantity == null || (reply.Quantity ?? i.AcceptedQuantity) is not decimal quantity
                || quantity < 0 || quantity > i.ReceivedQuantity))
                return Result.Fail(OfftakeWorkflowMessages.Invalid, 409);
            foreach (var line in disputed)
            {
                line.AcceptedQuantity = byItem[line.ShipmentItemId].Quantity ?? line.AcceptedQuantity;
                line.ReconciliationStatus = "Resolved";
                line.ReconciledAt = now;
            }
            ticket.TicketStatus = "Resolved";
            ticket.ResolvedAt = now;
            ticket.DecisionAt = now;
            ticket.ResolutionNotes = OfftakeWorkflowMessages.DeliveryAgreement;
            var allowTolerance = input.SettleWithinTolerance && !OfftakeScheduleService.HasNegotiatedShortage(
                await repository.DeliveryProposalHistoryAsync(id, ct), milestone.ContractMilestoneId);
            FinalizeInspection(milestone, disputed.Sum(i => i.AcceptedQuantity!.Value), now, allowTolerance);
            if (contract.Status == "Terminated")
                await QueueHeldFarmerPayoutAsync(buyerId, id, ticketId, now, ct);
            recipients.Add(actor.UserId);
            foreach (var notice in OfftakeContractNotices.Create(contract, recipients,
                         "MSG-OC-27", $"review:{id}:{ticketId}:{now.Ticks}",
                         now, ticket.ResolutionNotes))
            {
                repository.AddNotification(notice);
            }
            await unitOfWork.SaveChangesAsync(ct);
            if (completion is not null && contract.Status == "Active")
            {
                await completion.CompleteAfterPaymentAsync(recipients[0], id, actor.UserId, now, ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Result.Ok(OfftakeWorkflowMessages.DeliveryAgreement);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(conflict, 409);
        }
    }

    /// <summary>
    /// UC-WB-07: when the farmer cannot supply the remaining committed quantity and both parties settle the shortage
    /// externally, the buyer finalizes the milestone at its actual accepted quantity so the invoice issues and the
    /// contract can complete (refunding any unapplied deposit surplus via UC-FIN-10).
    /// </summary>
    public async Task<Result> SettleShortageAsync(long id, long milestoneId,
        OfftakeShortageSettlementRequest input, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input?.Reason, 500))
            return Result.Fail(OfftakeWorkflowMessages.RequiredReason);

        const string conflict = OfftakeWorkflowMessages.ShortageUnavailable;
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(Ineligible, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result.Fail(Unavailable, 404);
            var reason = input!.Reason!.Trim();
            var proposals = OfftakeDeliveryProposals.Read(await repository.DeliveryProposalHistoryAsync(id, ct));
            var selectedProposal = proposals.FirstOrDefault(proposal => proposal.Id == input.ProposalId
                && proposal.MilestoneId == milestoneId && proposal.ProposalType == OfftakeDeliveryProposals.ShortageType);
            if (selectedProposal?.Status == "Applied")
                return input.OutsideSettlementConfirmed && selectedProposal.SettlementReason == reason
                    ? Result.Ok(OfftakeWorkflowMessages.ShortageFinalized)
                    : Result.Fail(conflict, 409);

            var milestone = await repository.FindMilestoneForSettlementAsync(buyerId, id, milestoneId, ct);
            if (contract.Status != "Active" || milestone is null
                || milestone.ContractVersion.VersionNo != contract.CurrentVersionNo
                || milestone.MilestoneType != "DeliveryAndPayment"
                || milestone.DeliveryQuantity is not > 0
                || milestone.FulfillmentStatus == "Delivered"
                || milestone.AcceptedQuantity <= 0
                || milestone.AcceptedQuantity >= milestone.DeliveryQuantity.Value)
                return Result.Fail(conflict, 409);

            var approved = OfftakeDeliveryProposals.ApprovedFor(proposals, milestoneId);
            if (approved is null || approved.Id != input.ProposalId)
                return Result.Fail(OfftakeWorkflowMessages.ShortageApprovalRequired, 409);
            if (approved.Quantity != milestone.AcceptedQuantity)
                return Result.Fail(OfftakeWorkflowMessages.ShortageQuantityChanged, 409);
            if (!input.OutsideSettlementConfirmed)
                return Result.Fail(OfftakeWorkflowMessages.ShortageAgreementRequired);

            if (milestone.Shipments.Any(s => !s.ReceivedAt.HasValue
                    || s.ShipmentItems.Any(i => i.ReconciliationStatus is not ("Accepted" or "Resolved")))
                || await repository.HasOpenDeliveryDisputeAsync(id, null, ct))
                return Result.Fail(OfftakeWorkflowMessages.ShortageInspectionRequired, 409);

            var now = clock.GetUtcNow().UtcDateTime;
            repository.AddAudit(new AuditLog
            {
                PerformedByUserId = actor.UserId,
                EntityType = "FarmerOfftakeContract",
                EntityId = id,
                Action = OfftakeContractRules.ShortageSettledAction,
                NewValue = JsonSerializer.Serialize(new
                {
                    requestId = approved.Id,
                    milestoneId = milestone.ContractMilestoneId,
                    proposalId = approved.Id,
                    accepted = milestone.AcceptedQuantity,
                    committed = milestone.DeliveryQuantity,
                }),
                Reason = reason,
                OccurredAt = now,
            });
            FinalizeInspection(milestone, 0, now, settleWithinTolerance: false, shortageSettled: true);
            await unitOfWork.SaveChangesAsync(ct);

            var allDelivered = milestone.ContractVersion.ContractMilestones
                .Where(m => m.MilestoneType == "DeliveryAndPayment" && m.DeliveryQuantity > 0)
                .All(m => m.FulfillmentStatus == "Delivered");
            var refunds = allDelivered
                ? OfftakeTermination.QueueBuyerSurplusRefunds(contract, actor.UserId,
                    $"Hoàn tiền cọc dư sau khi chốt đợt giao theo thực tế ({reason})".Length > 500
                        ? reason : $"Hoàn tiền cọc dư sau khi chốt đợt giao theo thực tế ({reason})", now)
                : [];
            if (refunds.Count > 0)
            {
                foreach (var notice in OfftakeContractNotices.Create(contract,
                             await repository.OfftakeFinanceUsersAsync(ct), "MSG-OC-14",
                             $"shortage-surplus:{id}:{milestoneId}", now)
                             .Concat(OfftakeContractNotices.Create(contract, [actor.UserId], "MSG-OC-19",
                                 $"shortage-surplus-account:{id}:{milestoneId}", now)))
                {
                    repository.AddNotification(notice);
                }
                await unitOfWork.SaveChangesAsync(ct);
            }

            if (completion is not null && contract.Status == "Active")
            {
                await completion.CompleteAfterPaymentAsync(contract.FarmerProfile.UserId, id, actor.UserId, now, ct);
                await unitOfWork.SaveChangesAsync(ct);
            }

            var farmer = contract.FarmerProfile.UserId;
            foreach (var notice in OfftakeContractNotices.Create(contract, [farmer, actor.UserId],
                         "MSG-OC-27", $"shortage-settled:{id}:{milestoneId}:{approved.Id}", now,
                         OfftakeWorkflowMessages.ShortageFinalized + " "
                         + OfftakeWorkflowMessages.FinalizedQuantity(milestone.AcceptedQuantity,
                             milestone.ContractVersion.ContractLines.FirstOrDefault(l =>
                                 l.ContractLineId == milestone.ContractLineId)?.UnitSnapshot, reason)))
            {
                repository.AddNotification(notice);
            }
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return Result.Ok(contract.Status == "Completed"
                ? OfftakeWorkflowMessages.ShortageFinalizedComplete
                : refunds.Count > 0
                    ? OfftakeWorkflowMessages.ShortageFinalizedRefund
                    : milestone.PaymentStatus == "Paid"
                        ? OfftakeWorkflowMessages.ShortageFinalized
                        : OfftakeWorkflowMessages.ShortageFinalizedInvoice);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(conflict, 409);
        }
    }

    public async Task<Result> RequestTerminationAsync(
        long id, OfftakeBuyerTerminationRequest input, IFarmerComplaintFiles files, CancellationToken ct)
    {
        if (!OfftakeContractRules.Text(input.Reason, 500))
            return Result.Fail(OfftakeWorkflowMessages.TerminationReason);

        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(OfftakeWorkflowMessages.Forbidden, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result.Fail(Unavailable, 404);
            if (contract.Status == "Terminated" && contract.ContractTerminationRequest is { RequestKind: "Unilateral" } prior
                && prior.RequestedByUserId == actor.UserId)
                return Result.Ok(OfftakeWorkflowMessages.Terminated);
            if (contract.Status != "Active")
                return Result.Fail(OfftakeWorkflowMessages.TerminationActiveOnly, 409);
            return await TerminateNowAsync(contract, input.Reason!.Trim(), transaction, ct);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(OfftakeWorkflowMessages.Changed, 409);
        }
    }

    /// <summary>
    /// UC-WB-07: the buyer terminates an Active contract. It takes effect as soon as it is saved — no partner
    /// approval — stops new deliveries and keeps delivery, inspection, invoice and payment history for settlement.
    /// The available deposit is paid out to the Farmer (UC-FIN-10). While a DSP case is still open that payout is
    /// held and issued once the last case is settled (see <see cref="QueueHeldFarmerPayoutAsync"/>).
    /// </summary>
    private async Task<Result> TerminateNowAsync(B2bcontract contract, string reason, ITransaction transaction,
        CancellationToken ct)
    {
        if (contract.Status != "Active")
        {
            return Result.Fail("Chỉ chấm dứt được hợp đồng đang thực hiện. Hợp đồng chưa kích hoạt hãy dùng Hủy hợp đồng.", 409);
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var open = contract.ContractTerminationRequest;
        if (OfftakeTermination.IsOpen(open))
        {
            open!.RequestStatus = "Cancelled";
            open.ResolvedAt = now;
            open.DecisionReason = "Doanh nghiệp đã chấm dứt hợp đồng.";
        }
        var request = OfftakeTermination.EndUnilaterally(contract, actor.UserId, reason, now);
        var held = await repository.HasOpenDeliveryDisputeAsync(contract.B2bcontractId, null, ct);
        var payouts = held ? [] : OfftakeTermination.QueueFarmerPayout(contract, request, actor.UserId,
            OfftakeWorkflowMessages.FarmerPayoutReason, now);
        request.SettlementAmount = held ? null : payouts.Sum(p => p.Amount);
        foreach (var notice in OfftakeContractNotices.Create(contract,
                     [contract.FarmerProfile.UserId, actor.UserId], "MSG-OC-28",
                     $"unilateral:{contract.B2bcontractId}", now, reason))
        {
            repository.AddNotification(notice);
        }
        if (payouts.Count > 0)
        {
            NotifyFarmerPayout(contract, await repository.OfftakeFinanceUsersAsync(ct), now);
        }
        await unitOfWork.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Ok(held
            ? "Đã chấm dứt hợp đồng. Tiền cọc còn lại sẽ quyết toán cho nông dân sau khi các khiếu nại giao hàng được thống nhất."
            : payouts.Count > 0
                ? "Đã chấm dứt hợp đồng. Tiền cọc khả dụng được chuyển Finance chi cho nông dân."
                : "Đã chấm dứt hợp đồng. Không còn tiền cọc khả dụng cần quyết toán.");
    }

    /// <summary>
    /// UC-WB-07: after the last open DSP case of a terminated contract is settled, the held deposit
    /// payout to the Farmer is issued. The RequestKey keeps it from being created twice.
    /// </summary>
    private async Task QueueHeldFarmerPayoutAsync(long buyerId, long contractId, long settledTicketId,
        DateTime now, CancellationToken ct)
    {
        if (await repository.HasOpenDeliveryDisputeAsync(contractId, settledTicketId, ct)) return;
        var contract = await repository.FindManagedAsync(buyerId, contractId, ct);
        var request = contract?.ContractTerminationRequest;
        if (contract is not { Status: "Terminated" } || request is not { RequestKind: "Unilateral", RequestStatus: "Approved" }
            || request.RequestedByUserId == contract.FarmerProfile.UserId)
            return;
        var payouts = OfftakeTermination.QueueFarmerPayout(contract, request, actor.UserId,
            OfftakeWorkflowMessages.FarmerPayoutReason, now);
        if (payouts.Count == 0) return;
        request.SettlementAmount = (request.SettlementAmount ?? 0) + payouts.Sum(p => p.Amount);
        NotifyFarmerPayout(contract, await repository.OfftakeFinanceUsersAsync(ct), now);
    }

    private void NotifyFarmerPayout(B2bcontract contract, IEnumerable<long> finance, DateTime now)
    {
        foreach (var notice in OfftakeContractNotices.Create(contract, finance, "MSG-OC-14",
                         $"farmer-payout:{contract.B2bcontractId}", now)
                     .Concat(OfftakeContractNotices.Create(contract, [contract.FarmerProfile.UserId], "MSG-OC-31",
                         $"farmer-payout-account:{contract.B2bcontractId}", now)))
        {
            repository.AddNotification(notice);
        }
    }

    /// <summary>
    /// UC-WB-07 AF6: the buyer withdraws their own open termination request before it is decided.
    /// The contract and its obligations stay unchanged.
    /// </summary>
    public async Task<Result> CancelTerminationAsync(long id, long? requestId, CancellationToken ct)
    {
        const string conflict = "Yêu cầu chấm dứt không còn ở trạng thái có thể rút.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(Ineligible, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result.Fail(Unavailable, 404);
            var termination = contract.ContractTerminationRequest;
            if (!OfftakeTermination.IsOpen(termination) || termination!.RequestedByUserId != actor.UserId
                || requestId is { } expected && termination.ContractTerminationRequestId != expected)
                return Result.Fail(conflict, 409);
            var now = clock.GetUtcNow().UtcDateTime;
            var review = termination.RequestStatus == "PendingReview"
                || termination.RequestKind is "Violation" or "Breach";
            termination.RequestStatus = "Cancelled";
            termination.ResolvedAt = now;
            termination.DecisionReason = "Doanh nghiệp đã rút yêu cầu chấm dứt.";
            var recipients = new List<long> { contract.FarmerProfile.UserId, actor.UserId };
            if (review) recipients.AddRange(await repository.OfftakeReviewersAsync(ct));
            foreach (var notice in OfftakeContractNotices.Create(contract, recipients, "MSG-OC-25",
                         $"termination:{termination.ContractTerminationRequestId}:cancel", now))
            {
                repository.AddNotification(notice);
            }
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Ok(OfftakeWorkflowMessages.TerminationWithdrawn);
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(conflict, 409);
        }
    }

    public async Task<Result> DecideTerminationAsync(long id, OfftakeTerminationDecision input, CancellationToken ct)
    {
        if (input is null || input.Reason?.Length > 500 || (!input.Approve && !OfftakeContractRules.Text(input.Reason, 500)))
            return Result.Fail("Vui lòng nhập lý do từ chối đề nghị chấm dứt hợp đồng.");

        const string conflict = "Đề nghị chấm dứt hợp đồng không còn ở trạng thái chờ duyệt.";
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            if (await repository.ApprovedBuyerAsync(actor.UserId, ct) is not long buyerId)
                return Result.Fail(Ineligible, 403);
            var contract = await repository.FindManagedAsync(buyerId, id, ct);
            if (contract is null) return Result.Fail(Unavailable, 404);
            var termination = contract.ContractTerminationRequest;
            if (termination is not { RequestKind: "Agreement", RequestStatus: "Pending" }
                || termination.RequestedByUserId != contract.FarmerProfile.UserId
                || input.RequestId is { } requestId && termination.ContractTerminationRequestId != requestId
                || !OfftakeTermination.Eligible(contract))
            {
                return Result.Fail(conflict, 409);
            }
            var now = clock.GetUtcNow().UtcDateTime;
            if (!OfftakeTermination.Decide(contract, termination, actor.UserId,
                    input.Approve, input.Reason, now))
            {
                return Result.Fail(FarmerBusinessMessages.Text("MSG122"), 409);
            }
            var code = input.Approve ? "MSG160" : "MSG161";
            foreach (var notice in OfftakeContractNotices.Create(
                         contract, [contract.FarmerProfile.UserId, actor.UserId], code,
                         $"termination:{termination.ContractTerminationRequestId}:{now.Ticks}", now, input.Reason))
            {
                repository.AddNotification(notice);
            }
            if (input.Approve && termination.SettlementAmount > 0)
            {
                foreach (var notice in OfftakeContractNotices.Create(contract,
                             await repository.OfftakeFinanceUsersAsync(ct), "MSG-OC-14",
                             $"finance-termination:{termination.ContractTerminationRequestId}", now))
                {
                    repository.AddNotification(notice);
                }
            }
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Ok(FarmerBusinessMessages.Text(code));
        }
        catch (Exception ex) when (errors.IsConflict(ex))
        {
            return Result.Fail(conflict, 409);
        }
    }

    internal static void FinalizeInspection(ContractMilestone milestone, decimal accepted, DateTime now,
        bool settleWithinTolerance, bool shortageSettled = false)
    {
        milestone.AcceptedQuantity += accepted;
        milestone.FulfillmentStatus = shortageSettled || milestone.AcceptedQuantity >= milestone.DeliveryQuantity
            ? "Delivered" : "PartiallyShipped";
        var canSettle = shortageSettled && milestone.AcceptedQuantity > 0
            || milestone.DeliveryQuantity is > 0
                && (milestone.AcceptedQuantity == milestone.DeliveryQuantity.Value
                    || settleWithinTolerance && OfftakeContractRules.WithinTolerance(
                        milestone.AcceptedQuantity, milestone.DeliveryQuantity.Value));
        var terminated = milestone.ContractVersion.B2bcontract?.Status == "Terminated";
        if (milestone.MilestoneType != "DeliveryAndPayment"
            || (!canSettle && !(terminated && milestone.AcceptedQuantity > 0))) return;
        var items = milestone.Shipments.SelectMany(s => s.ShipmentItems).ToList();
        if (items.Any(i => i.ReconciliationStatus is not ("Accepted" or "Resolved")
                || i.OrderItemBatchAllocation.OrderItem.ContractLineId != milestone.ContractLineId)
            || milestone.ContractVersion.ContractLines.SingleOrDefault(l => l.ContractLineId == milestone.ContractLineId)
                is not { PriceType: "Fixed", AgreedPrice: > 0 })
            return;

        milestone.FulfillmentStatus = "Delivered";
        var previousInvoices = milestone.Invoices
            .Where(i => i.InvoiceNumber.StartsWith("OFT-INV-", StringComparison.Ordinal)
                && i.InvoiceStatus != "Cancelled").ToList();
        var billedItems = previousInvoices.SelectMany(i => i.InvoiceLines)
            .Select(l => l.ShipmentItemId).ToHashSet();
        var unbilledItems = items.Where(i => i.AcceptedQuantity > 0
            && !billedItems.Contains(i.ShipmentItemId)).ToList();
        if (unbilledItems.Count == 0) return;

        var openInvoice = previousInvoices.SingleOrDefault(i => i.InvoiceStatus is "Issued" or "PartiallyPaid");
        var refreshedDue = OfftakeContractRules.FinalInvoiceDeadline(now, milestone.DueDate);
        if (openInvoice is not null
            && refreshedDue > OfftakeContractRules.EffectiveInvoiceDeadline(openInvoice, milestone.DueDate))
        {
            openInvoice.DueAt = refreshedDue;
        }
        var invoice = openInvoice ?? new Invoice
        {
            InvoiceNumber = milestone.Invoices.Count == 0
                ? $"OFT-INV-{milestone.ContractMilestoneId}"
                : $"OFT-INV-{milestone.ContractMilestoneId}-{milestone.Invoices.Count + 1}",
            IssuedAt = now,
            DueAt = refreshedDue,
            InvoiceStatus = "Issued"
        };
        foreach (var item in unbilledItems)
        {
            var orderItem = item.OrderItemBatchAllocation.OrderItem;
            invoice.InvoiceLines.Add(new InvoiceLine
            {
                ShipmentItem = item, Quantity = item.AcceptedQuantity!.Value, UnitPriceSnapshot = orderItem.UnitPriceSnapshot,
                LineAmount = decimal.Round(item.AcceptedQuantity.Value * orderItem.UnitPriceSnapshot, 2, MidpointRounding.AwayFromZero)
            });
        }
        invoice.TotalAmount = invoice.InvoiceLines.Sum(l => l.LineAmount);
        if (invoice.TotalAmount <= 0) return;
        var remaining = invoice.TotalAmount - invoice.PaymentInvoiceAllocations.Sum(a => a.Amount);
        foreach (var allocation in milestone.ContractDepositAllocations.Where(a =>
                     OfftakeContractRules.Verified(a.PaymentTransaction.PaymentStatus) && a.PaymentTransaction.PaidAt != null))
        {
            if (remaining <= 0) break;
            var availableDeposit = allocation.Amount - allocation.PaymentInvoiceAllocations.Sum(a => a.Amount);
            var amount = Math.Min(remaining, availableDeposit);
            if (amount <= 0) continue;
            invoice.PaymentInvoiceAllocations.Add(new PaymentInvoiceAllocation
            {
                PaymentTransaction = allocation.PaymentTransaction, ContractDepositAllocation = allocation,
                Amount = amount, CreatedAt = now, RequestKey = Guid.NewGuid().ToString("N")
            });
            remaining -= amount;
        }
        milestone.Amount = milestone.PaidAmount + remaining;
        milestone.PaymentStatus = remaining == 0
            ? "Paid"
            : milestone.PaidAmount > 0 ? "PartiallyPaid" : "Unpaid";
        if (remaining == 0)
            invoice.InvoiceStatus = "Paid";
        if (openInvoice is null)
            milestone.Invoices.Add(invoice);
    }

    public async Task<Result<OfftakeTrackingPage>> TrackAsync(bool orders,
        OfftakeTrackingQuery query, CancellationToken ct)
    {
        if (query.Page is < 1 or > 1000000 || query.PageSize is < 1 or > 100
            || query.Keyword?.Length > 100 || query.Product?.Length > 100
            || query.Status?.Length > 50 || query.From > query.To || query.To == DateOnly.MaxValue
            || query.From == DateOnly.MinValue)
        {
            return Result<OfftakeTrackingPage>.Fail("Bộ lọc không hợp lệ.");
        }

        var page = await repository.TrackAsync(actor.UserId, orders, query, ct);
        return Result<OfftakeTrackingPage>.Ok(page);
    }

    public async Task<Result<OfftakeTrackingDetail>> DetailAsync(bool orders, long id,
        CancellationToken ct)
    {
        var detail = id <= 0 ? null : await repository.DetailAsync(actor.UserId, orders, id, ct);
        if (detail is { Status: "AwaitingDeposit", DepositDue: DateOnly due })
            detail = detail with { DepositOverdue = due < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(7)) };
        return detail is null ? Result<OfftakeTrackingDetail>.Fail(Unavailable, 404)
            : Result<OfftakeTrackingDetail>.Ok(detail);
    }

    public async Task<Result<OfftakeTrackingDetail>> FarmerDetailAsync(long id,
        CancellationToken ct)
    {
        var detail = id <= 0 ? null : await repository.FarmerDetailAsync(actor.UserId, id, ct);
        return detail is null ? Result<OfftakeTrackingDetail>.Fail(Unavailable, 404)
            : Result<OfftakeTrackingDetail>.Ok(detail);
    }

    public static string ProposalReviewPath(long id) => $"/Farmer/offtake-proposal.html?id={id}";

    private void RecordBuyerConfirmation(ContractVersion version, DateTime now)
    {
        version.ContractSignatures.Add(new ContractSignature
        {
            SignedByUserId = actor.UserId, PartyRole = Buyer, ConfirmationStatus = Confirmed,
            ConfirmationMethod = "InApp", ConfirmedAt = now
        });
    }

    private static bool IsNegotiating(B2bcontract contract) =>
        contract.Status is "Negotiating" or "UnderNegotiation" or "Rejected";

    private bool ProposalResponseExpired(B2bcontract contract) =>
        contract.Status == "Expired" || (OfftakeContractRules.AwaitingResponse(contract.Status)
            && contract.ContractVersions.Any(v => v.VersionNo == contract.CurrentVersionNo
                && v.VersionStatus == "Pending" && OfftakeContractRules.Expired(v, clock.GetUtcNow().UtcDateTime)));

    public static int TermsRejectionCount(B2bcontract contract) =>
        contract.ContractVersions.Count(v => v.VersionStatus == "Rejected"
            && v.DepositReturnReason is null && !string.IsNullOrWhiteSpace(v.FeedbackReason));

    private ContractVersion? EditableVersion(B2bcontract contract, bool revision)
    {
        if (!revision && contract.Status != "Draft") return null;
        if (contract.Status == "Rejected")
            return TermsRejectionCount(contract) <= 3
                ? contract.ContractVersions.SingleOrDefault(v => v.VersionNo == contract.CurrentVersionNo && v.VersionStatus == "Rejected")
                : null;
        var proposer = revision ? contract.FarmerProfile.UserId : actor.UserId;
        return contract.ContractVersions.SingleOrDefault(v =>
            v.VersionNo == contract.CurrentVersionNo && v.ProposedByUserId == proposer
            // A Farmer amendment (FeedbackReason) may carry a deposit; a deposit-only proposal is confirmed or returned instead.
            && v.VersionStatus == "Pending" && (v.FarmerProposedDeposit == null || v.FeedbackReason != null)
            && !OfftakeContractRules.Expired(v, clock.GetUtcNow().UtcDateTime) && (revision
                ? !v.ContractSignatures.Any(s => (s.PartyRole is Buyer or "Buyer") && s.ConfirmationStatus == Confirmed)
                : v.ContractSignatures.Count == 0));
    }

    private OfftakeProposalRequest? EditableProposal(B2bcontract contract, ContractVersion? current, bool revision)
    {
        if (!revision || current is null || current.ProposedByUserId == actor.UserId) return ReadSnapshot(current);
        // Farmer amendments store the requested changes separately from the buyer's proposal fields.
        return contract.ContractVersions
            .Where(v => v.VersionNo < current.VersionNo && v.ProposedByUserId == actor.UserId)
            .OrderByDescending(v => v.VersionNo).Select(ReadSnapshot).FirstOrDefault(p => p is not null);
    }

    private ContractVersion AddProposalVersion(B2bcontract contract, OfftakeProposalRequest request,
        OfftakeProduct product, string snapshot, string hash, DateTime now)
    {
        var version = new ContractVersion
        {
            VersionNo = contract.CurrentVersionNo, ProposedByUserId = actor.UserId, VersionStatus = "Pending",
            TermsAndConditions = request.DeliveryTerms!.Trim(),
            LineSnapshotJson = snapshot, DocumentHash = hash, CreatedAt = now
        };
        var line = new ContractLine
        {
            ProductId = product.Id, UnitSnapshot = product.Unit,
            CommittedQuantity = request.Quantity, PriceType = "Fixed",
            AgreedPrice = request.UnitPrice, ContractVersion = version
        };
        contract.ContractVersions.Add(version);
        contract.ContractLines.Add(line);
        contract.ContractMilestones.Add(new ContractMilestone
        {
            ContractLine = line, ContractVersion = version, MilestoneType = "DeliveryAndPayment",
            MilestoneTitle = "Giao hàng theo đề xuất", DueDate = request.DeliveryDate,
            DeliveryQuantity = request.Quantity, Amount = OfftakeProposalValidator.Total(request),
            FulfillmentStatus = "Pending", PaymentStatus = "Unpaid"
        });
        return version;
    }

    private async Task SubmitAsync(B2bcontract contract, ContractVersion version, DateTime now,
        CancellationToken ct)
    {
        var proposal = ReadSnapshot(version);
        version.ResponseDueAtUtc = now.AddDays(OfftakeContractRules.ResponseDays(proposal));
        RecordBuyerConfirmation(version, now);
        contract.Status = "PendingApproval";
        var contractId = contract.B2bcontractId;
        var farmerUserId = await repository.FarmerUserIdAsync(contract.FarmerProfileId, ct);
        var content = $"Bạn nhận được đề xuất hợp đồng Offtake {contract.ContractNumber} "
            + $"(phiên bản {version.VersionNo}). Vui lòng đăng nhập AgriSustain để xem điều khoản.";
        var payload = JsonSerializer.Serialize(new
        {
            EventKey = $"offtake-proposal:{contractId}:{version.VersionNo}",
            ReviewPath = ProposalReviewPath(contractId),
            VersionNo = version.VersionNo
        });
        foreach (var channel in new[] { "InApp", "Email" })
        {
            repository.AddNotification(new Notification
            {
                UserId = farmerUserId,
                Title = $"[AgriSustain] Đề xuất Offtake {contract.ContractNumber}",
                Content = content,
                NotificationType = ProposalNotificationType,
                DeliveryChannel = channel,
                DeliveryStatus = channel == "Email" ? "Pending" : "Sent",
                SentAt = now,
                RelatedRecordType = "B2BContract",
                RelatedRecordId = contractId,
                PayloadJson = payload
            });
        }
    }

    public static OfftakeProposalRequest? ReadSnapshot(ContractVersion? version)
    {
        if (string.IsNullOrWhiteSpace(version?.LineSnapshotJson))
        {
            return null;
        }
        try
        {
            var proposal = JsonSerializer.Deserialize<OfftakeProposalRequest>(
                version.LineSnapshotJson);
            return proposal is not null && OfftakeProposalValidator.IsValid(proposal)
                ? proposal : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool FitsDepositWindow(OfftakeProposalRequest proposal, DateTime now) =>
        OfftakeContractRules.DepositDeadline(proposal.DeliveryDate,
            now.AddDays(OfftakeContractRules.ResponseDays(proposal)), proposal.DepositDays ?? 3).HasValue;

    private static string? ProductLimitError(OfftakeProduct product, OfftakeProposalRequest request)
    {
        if (request.Quantity < product.MinimumQuantity || request.Quantity > product.AvailableQuantity)
            return $"MSG-OC-11 – Số lượng phải đạt mức sỉ {product.MinimumQuantity:G29} và không vượt sản lượng còn lại {product.AvailableQuantity:G29} {product.Unit}.";
        if (product.EligibleSeasons is { } seasons && !seasons.Any(s =>
                s.AvailableQuantity >= request.Quantity && s.Harvest <= request.DeliveryDate
                && request.ValidUntil.DayNumber - s.Harvest.DayNumber <= 60))
            return $"MSG-OC-13 – {FarmerBusinessMessages.Text("MSG-OC-13")}";
        return null;
    }

    private static bool UsesProductUnit(OfftakeProduct product, OfftakeProposalRequest request) =>
        request.QuantityUnit is null || request.QuantityUnit == product.Unit;

    private static string Snapshot(OfftakeProposalRequest request) =>
        JsonSerializer.Serialize(request with
        {
            DeliveryTerms = request.DeliveryTerms?.Trim(), PaymentTerms = request.PaymentTerms?.Trim()
        });

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
