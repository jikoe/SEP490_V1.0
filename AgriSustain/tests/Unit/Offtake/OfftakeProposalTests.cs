using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Application.Validators;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AgriSustain.UnitTests.Offtake;

[Trait("UseCase", "UC-WB-05")]
public sealed class OfftakeProposalTests
{
    [Fact]
    public async Task ProposalEmailOutcomeFailureAndRetry_DoNotRepeatBusinessCommitOrInAppNotice()
    {
        var store=new OfftakeTestStore();
        Assert.True((await store.Service().ProposeAsync(Proposal(),default)).Success);
        var contract=Assert.IsType<B2bcontract>(store.Contract);
        var version=Assert.Single(contract.ContractVersions);
        var email=Assert.Single(store.Notices,n=>n.DeliveryChannel=="Email");
        var inApp=Assert.Single(store.Notices,n=>n.DeliveryChannel=="InApp");
        var delivery=new OrderNotificationService(new AgriSustain.UnitTests.UT1X.OrderDouble { Order=new SellerOrder() });
        var at=new DateTime(2026,11,9,0,0,0,DateTimeKind.Utc);
        delivery.RecordDeliveryResult(email,false,at);
        Assert.Equal("Failed",email.DeliveryStatus);Assert.Equal(1,email.RetryCount);
        Assert.Equal("Sent",inApp.DeliveryStatus);Assert.Equal("PendingApproval",contract.Status);
        Assert.Single(version.ContractSignatures);Assert.Equal(1,store.Commits);
        // SQL worker retry/claim selection is separately exercised by VerifyEmailRetryAsync.
        delivery.RecordDeliveryResult(email,true,at.AddMinutes(1));
        Assert.Equal("Sent",email.DeliveryStatus);Assert.Equal(1,email.RetryCount);
        Assert.Equal(2,store.Notices.Count);Assert.Equal(1,store.Commits);Assert.Single(contract.ContractVersions);
        Assert.Single(version.ContractSignatures);
    }

    [Fact(DisplayName = "[UC-WB-05 #001] Accept complete proposal terms")]
    public void AcceptsCompleteProposal()
    {
        Assert.True(OfftakeProposalValidator.IsValid(Proposal()));
        Assert.True(OfftakeProposalValidator.HasCompleteArticles(Proposal()));
    }

    [Fact]
    public async Task BuyerProposalCannotSetOrReplaceTheStoredDeposit()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal() with { Quantity = 1, UnitPrice = 104.99m, DepositAmount = 1 };

        var created = await service.ProposeAsync(proposal, default, draft: true);
        Assert.True(created.Success, created.Message);
        Assert.Equal(0m, store.Contract!.DepositAmount);
        Assert.Equal(0m, (await service.DraftAsync(created.Data!.Id, default)).Data!.Proposal.DepositAmount);

        store.Contract.DepositAmount = 15;
        Assert.Equal(0m, (await service.DraftAsync(created.Data!.Id, default)).Data!.Proposal.DepositAmount);

        var updated = await service.UpdateDraftAsync(created.Data!.Id, 1,
            proposal with { UnitPrice = 105m, DepositAmount = 27 }, true, default);
        Assert.True(updated.Success, updated.Message);
        Assert.Equal(0m, store.Contract.DepositAmount);
        var current = store.Contract.ContractVersions.Single(v => v.VersionNo == store.Contract.CurrentVersionNo);
        Assert.Equal(0m, System.Text.Json.JsonSerializer.Deserialize<OfftakeProposalRequest>(
            current.LineSnapshotJson!)!.DepositAmount);
        Assert.Equal(105m, Assert.Single(current.ContractMilestones).Amount);
    }

    [Fact(DisplayName = "[UC-WB-05 #002] Reject incomplete terms without creating a proposal")]
    public async Task RejectsNewProposalWithMissingArticle()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal() with { DeliveryTerms = "Điều 1: Cam kết\n  " };

        var result = await service.ProposeAsync(proposal, default);

        Assert.False(result.Success);
        Assert.Null(store.Contract);
        Assert.False(OfftakeProposalValidator.HasCompleteArticles(Proposal() with { DeliveryTerms = "Giao tại kho" }));
    }

    [Theory]
    [InlineData("Điều 1: Nội dung hợp đồng\n  Cung ứng theo thỏa thuận.")]
    [InlineData("Điều 1: Phạm vi\n  Các bên thống nhất.\n\nĐiều 2: Điều kiện riêng\n  Kiểm nhận tại kho.")]
    public async Task SavesCustomArticlesWithoutSeparatePaymentText(string terms)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal() with { DeliveryTerms = terms, PaymentTerms = null };
        var saved = await service.ProposeAsync(proposal, default, draft: true);
        Assert.True(saved.Success, saved.Message);
        var draft = await service.DraftAsync(saved.Data!.Id, default);
        Assert.Equal(terms, draft.Data?.Proposal.DeliveryTerms);
    }

    [Theory]
    [InlineData("Điều 1: \n  Có nội dung")]
    [InlineData("Điều 1: Phạm vi\n  Có nội dung\n\nĐiều 3: Thiếu điều 2\n  Có nội dung")]
    [InlineData("Điều 1: Phạm vi\n  Có nội dung\n\nĐiều 2: Để trống\n  ")]
    public void RejectsMissingCustomTitlesOrContents(string terms) =>
        Assert.False(OfftakeProposalValidator.HasCompleteArticles(Proposal() with { DeliveryTerms = terms, PaymentTerms = null }));

    [Fact(DisplayName = "[UC-WB-05 #003] Accept 10000 characters at the validation boundary")]
    public void AcceptsMaximumArticleLength() =>
        Assert.True(OfftakeProposalValidator.IsValid(Proposal() with { DeliveryTerms = new string('x', 10000) }));

    [Fact(DisplayName = "[UC-WB-05 #004] Reject 10001 characters at the validation boundary")]
    public void RejectsExcessArticleLength() =>
        Assert.False(OfftakeProposalValidator.IsValid(Proposal() with { DeliveryTerms = new string('x', 10001) }));

    [Fact(DisplayName = "[UC-WB-05 #005] Use the supplier product unit and preserve the quantity")]
    public async Task DraftUsesOnlyTheProductUnit()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal() with { Quantity = 1500, QuantityUnit = "kg" };

        var created = await service.ProposeAsync(proposal, default, draft: true);
        var draft = await service.DraftAsync(10, default);

        Assert.Equal(201, created.StatusCode);
        Assert.Equal("kg", draft.Data!.Proposal.QuantityUnit);
        Assert.Equal(new OfftakeQuantityUnit("kg", 1), Assert.Single(draft.Data.Product!.QuantityUnits));
        var line = Assert.Single(store.Contract!.ContractLines);
        Assert.Equal("kg", line.UnitSnapshot);
        Assert.Equal(1500m, line.CommittedQuantity);
        Assert.Equal(15000000m, Assert.Single(store.Contract.ContractMilestones).Amount);
    }

    [Theory(DisplayName = "[UC-WB-05 #006] Reject units other than the product unit")]
    [InlineData("tấn")]
    [InlineData("thùng")]
    public async Task RejectsAnotherUnitOnCreateAndUpdate(string unit)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal();
        var changedUnit = proposal with { QuantityUnit = unit };

        var result = await service.ProposeAsync(changedUnit, default);
        Assert.Null(result.Data);
        Assert.Null(store.Contract);

        var created = await service.ProposeAsync(proposal, default, draft: true);
        Assert.True(created.Success);
        var updated = await service.UpdateDraftAsync(created.Data!.Id, 1, changedUnit, false, default);
        Assert.Null(updated.Data);
        Assert.Equal(1, store.Contract!.CurrentVersionNo);
    }

    [Fact(DisplayName = "[UC-WB-05 #007] Reject invalid quantity precision, dates, terms and deposit")]
    public void RejectsInvalidPrecisionAndDeliveryOutsideValidity()
    {
        var proposal = Proposal();

        Assert.False(OfftakeProposalValidator.IsValid(proposal with { Quantity = 0.0001m }));
        Assert.False(OfftakeProposalValidator.IsValid(proposal with
        {
            DeliveryDate = proposal.ValidUntil.AddDays(1)
        }));
        Assert.False(OfftakeProposalValidator.IsValid(proposal with { DeliveryTerms = " " }));
        Assert.False(OfftakeProposalValidator.IsValid(proposal with { DepositAmount = 100001 }));
    }

    [Theory]
    [InlineData(-1, 3, false)]
    [InlineData(0, 2, false)]
    [InlineData(0, 3, true)]
    [InlineData(1, 3, true)]
    public async Task EnforcesCurrentEffectiveDateAndThreeDayDeliveryLeadTime(int startOffset, int leadTime, bool accepted)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal();
        var start = proposal.ValidFrom.AddDays(startOffset);
        var edited = proposal with
        {
            ValidFrom = start, DeliveryDate = start.AddDays(leadTime), ReplyDays = 1, DepositDays = 1
        };

        Assert.Equal(accepted, (await service.ProposeAsync(edited, default)).Success);

        var draftStore = new OfftakeTestStore();
        var draftService = draftStore.Service();
        var draft = await draftService.ProposeAsync(proposal, default, draft: true);
        Assert.Equal(accepted, (await draftService.UpdateDraftAsync(draft.Data!.Id, 1, edited, true, default)).Success);
    }

    [Fact(DisplayName = "[UC-WB-05 #008] Submit version one once and reject changed terms with the same key")]
    public async Task SubmitConfirmsExactVersionAndRejectsReusingKeyForChangedTerms()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        var proposal = Proposal();

        var created = await service.ProposeAsync(proposal, default);
        var repeated = await service.ProposeAsync(proposal, default);
        var changed = await service.ProposeAsync(proposal with { Quantity = 12 }, default);
        var changedDeposit = await service.ProposeAsync(proposal with { DepositAmount = 0 }, default);

        Assert.Equal(201, created.StatusCode);
        Assert.StartsWith("MSG34", created.Message);
        Assert.Equal(created.Data, repeated.Data);
        Assert.Equal(409, changed.StatusCode);
        Assert.Equal(created.Data, changedDeposit.Data);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        Assert.Equal("PendingApproval", contract.Status);
        var version = Assert.Single(contract.ContractVersions);
        Assert.Equal(1, version.VersionNo);
        Assert.Equal(version.CreatedAt.AddDays(7), version.ResponseDueAtUtc);
        var signature = Assert.Single(version.ContractSignatures);
        Assert.Equal("Confirmed", signature.ConfirmationStatus);
        Assert.Equal("WholesaleBuyer", signature.PartyRole);
        Assert.Equal(store.UserId, signature.SignedByUserId);
        Assert.Same(version, Assert.Single(contract.ContractLines).ContractVersion);
        Assert.Equal(2, store.Notices.Count);
        Assert.Single(store.Notices, notice => notice.DeliveryChannel == "Email"
            && notice.DeliveryStatus == "Pending" && notice.UserId == 7);
        Assert.Equal(1, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-05 #009] Reject a buyer without an approved business profile")]
    public async Task RejectsUnapprovedBuyerBeforeAddingProposal()
    {
        var store = new OfftakeTestStore { ApprovedBuyerId = null };

        var result = await store.Service().ProposeAsync(Proposal(), default);

        Assert.Equal(403, result.StatusCode);
        Assert.Null(store.Contract);
        Assert.Empty(store.Notices);
        Assert.Equal(0, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-05 #010] Reject an unavailable farmer-product combination")]
    public async Task RejectsMissingProductBeforeAddingProposal()
    {
        var store = new OfftakeTestStore { ProductAvailable = false };

        var result = await store.Service().ProposeAsync(Proposal(), default);

        Assert.Equal(400, result.StatusCode);
        Assert.StartsWith("MSG48", result.Message);
        Assert.Null(store.Contract);
        Assert.Equal(0, store.Commits);
    }

    [Fact(DisplayName = "[UC-WB-05 #011] Report a save conflict without committing or notifying")]
    public async Task SaveConflictReturnsMsg49WithoutCommit()
    {
        var store = new OfftakeTestStore { SaveConflict = new InvalidOperationException("Duplicate proposal") };

        var result = await store.Service().ProposeAsync(Proposal(), default);

        Assert.Equal(409, result.StatusCode);
        Assert.StartsWith("MSG49", result.Message);
        Assert.Null(result.Data);
        Assert.Empty(store.Notices);
        Assert.Equal(0, store.Commits);
    }

    [Theory]
    [InlineData(0, 3, 10)]
    [InlineData(15, 3, 10)]
    [InlineData(7, 8, 10)]
    [InlineData(7, 3, 1501)]
    public async Task SubmissionRejectsInvalidDeadlinesOrCapacity(int replyDays, int depositDays, int quantity)
    {
        var store = new OfftakeTestStore();
        var result = await store.Service().ProposeAsync(Proposal() with {
            ReplyDays = replyDays, DepositDays = depositDays, Quantity = quantity
        }, default);
        Assert.False(result.Success);
        Assert.Null(store.Contract);
    }

    [Fact]
    public async Task QuantityCannotCombineSeasonsAndMustFitDeliveryOnTheSameSeason()
    {
        var proposal = Proposal();
        var store = new OfftakeTestStore
        {
            Seasons = [
                new(proposal.DeliveryDate.AddDays(-2), 5),
                new(proposal.DeliveryDate.AddDays(1), 5)
            ]
        };
        var service = store.Service();

        var overCapacity = await service.ProposeAsync(proposal with { Quantity = 8 }, default);
        Assert.StartsWith("MSG-OC-11", overCapacity.Message);

        store.Seasons = [new(proposal.DeliveryDate.AddDays(-2), 4), new(proposal.DeliveryDate.AddDays(1), 5)];
        var incompatibleSchedule = await service.ProposeAsync(proposal with { Quantity = 5 }, default);
        Assert.StartsWith("MSG-OC-13", incompatibleSchedule.Message);
        Assert.Null(store.Contract);
    }

    [Theory]
    [InlineData(6, 14, "Hạn trả lời")]
    [InlineData(2, 13, "Hạn cọc")]
    [InlineData(2, 14, null)]
    public void ScheduleChecksReplyAndDepositAgainstContractEnd(int replyDays, int endDay, string? expectedError)
    {
        var today = new DateOnly(2026, 12, 9);
        var end = new DateOnly(2026, 12, endDay);
        var proposal = Proposal() with
        {
            ValidFrom = today,
            ValidUntil = end,
            DeliveryDate = end,
            ReplyDays = replyDays,
            DepositDays = 1
        };

        var error = OfftakeProposalValidator.ScheduleError(proposal, today);
        if (expectedError is null)
            Assert.Null(error);
        else
            Assert.StartsWith(expectedError, error);
    }

    [Fact]
    public void DepositDeadlineSkipsWeekendAndEndsBeforeDelivery()
    {
        var friday = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 9), OfftakeContractRules.DepositDueDate(friday, 3, new(2026, 12, 20)));
        Assert.Equal(new DateOnly(2026, 12, 6), OfftakeContractRules.DepositDueDate(friday, 3, new(2026, 12, 7)));
    }

    // UC-WB-05: goods value is 10 x 10,000 = 100,000 VND, so the deposit must be 10,000..80,000 (10–80%).
    [Theory]
    [InlineData(10000, "AwaitingDeposit")]
    [InlineData(80000, "AwaitingDeposit")]
    public async Task BuyerUsesFarmerDepositAndTheAgreedWorkingDayLimit(int proposedDeposit, string expectedStatus)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        Assert.True((await service.ProposeAsync(Proposal() with { ReplyDays = 14, DepositDays = 1 }, default)).Success);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        var version = Assert.Single(contract.ContractVersions);
        Assert.Equal(version.CreatedAt.AddDays(14), version.ResponseDueAtUtc);
        contract.Status = "Negotiating";
        contract.FarmerProfile = new FarmerProfile { UserId = 7 };
        version.FarmerProposedDeposit = proposedDeposit;
        version.ContractSignatures.Add(new ContractSignature
        {
            PartyRole = "Farmer", SignedByUserId = 7, ConfirmationStatus = "Confirmed", ConfirmedAt = version.CreatedAt
        });

        var result = await service.ConfirmFarmerDepositAsync(contract.B2bcontractId, version.VersionNo, default);

        Assert.True(result.Success, result.Message);
        Assert.Equal(expectedStatus, contract.Status);
        Assert.Equal(proposedDeposit, contract.DepositAmount);
        Assert.Equal(proposedDeposit == 0 ? (DateTime?)null : new DateTime(2026, 11, 10, 17, 0, 0, DateTimeKind.Utc),
            contract.DepositDueAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9000)]
    [InlineData(81000)]
    public async Task BuyerCannotConfirmDepositOutsideTenToEightyPercent(int proposedDeposit)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        Assert.True((await service.ProposeAsync(Proposal() with { ReplyDays = 14, DepositDays = 1 }, default)).Success);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        var version = Assert.Single(contract.ContractVersions);
        contract.Status = "Negotiating";
        contract.FarmerProfile = new FarmerProfile { UserId = 7 };
        version.FarmerProposedDeposit = proposedDeposit;
        version.ContractSignatures.Add(new ContractSignature
        {
            PartyRole = "Farmer", SignedByUserId = 7, ConfirmationStatus = "Confirmed", ConfirmedAt = version.CreatedAt
        });

        var result = await service.ConfirmFarmerDepositAsync(contract.B2bcontractId, version.VersionNo, default);

        Assert.False(result.Success);
        Assert.Equal("Negotiating", contract.Status);
    }

    [Fact]
    [Trait("UseCase", "UC-WB-07")]
    [Trait("UseCase", "UC-FIN-10")]
    public async Task BuyerTerminationQueuesOnlyTheAvailableVerifiedDepositForTheFarmer()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        Assert.True((await service.ProposeAsync(Proposal(), default)).Success);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        contract.Status = "Active";
        contract.FarmerProfile = new FarmerProfile { UserId = 7 };
        var receipt = new PaymentTransaction
        {
            PaymentTransactionId = 1, PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded", Amount = 50000,
            PaidAt = new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc),
            ContractDepositAllocations = [new() { Amount = 50000, PaymentInvoiceAllocations = [new() { Amount = 10000 }] }],
            RefundTransactions = [new() { Amount = 5000, RefundStatus = RefundTransaction.StatusPending }]
        };
        contract.PaymentTransactions.Add(receipt);
        contract.PaymentTransactions.Add(new PaymentTransaction
        {
            PaymentTransactionId = 2, PaymentPurpose = "ContractDeposit", PaymentStatus = "Pending", Amount = 20000
        });
        var input = new OfftakeBuyerTerminationRequest("Immediate", " ", null, null, null);
        Assert.Equal(400, (await service.RequestTerminationAsync(contract.B2bcontractId, input, store, default)).StatusCode);
        Assert.Empty(contract.TerminationRequests);

        var valid = input with { Reason = "Đổi kế hoạch thu mua." };
        Assert.True((await service.RequestTerminationAsync(contract.B2bcontractId, valid, store, default)).Success);
        Assert.True((await service.RequestTerminationAsync(contract.B2bcontractId, valid, store, default)).Success);

        Assert.Equal("Terminated", contract.Status);
        var termination = Assert.Single(contract.TerminationRequests);
        Assert.Equal("Unilateral", termination.RequestKind);
        Assert.Equal("Approved", termination.RequestStatus);
        Assert.Equal(35000m, termination.SettlementAmount);
        var payout = Assert.Single(termination.RefundTransactions);
        Assert.Same(receipt, payout.PaymentTransaction);
        Assert.Equal(35000m, payout.Amount);
        Assert.Equal(RefundTransaction.StatusPending, payout.RefundStatus);
        Assert.True(payout.PaysFarmer);
        foreach (var recipient in new[] { 7L, store.UserId })
            Assert.Equal(new[] { "Email", "InApp" }, store.Notices.Where(n => n.UserId == recipient
                && n.PayloadJson!.Contains("unilateral:")).Select(n => n.DeliveryChannel).Order().ToArray());
    }

    [Fact]
    [Trait("UseCase", "UC-WB-06")]
    public async Task BuyerCanOnlyApproveCurrentAgreementAndRefundVerifiedUnusedDepositOnce()
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        Assert.True((await service.ProposeAsync(Proposal(), default)).Success);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        contract.Status = "Active";
        contract.FarmerProfile = new FarmerProfile { UserId = 7 };
        var oldRefund = new RefundTransaction { Amount = 100, RefundStatus = "Pending" };
        var payment = new PaymentTransaction
        {
            PaymentTransactionId = 20, PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded",
            Amount = 500, PaidAt = contract.CreatedAt
        };
        payment.RefundTransactions.Add(oldRefund);
        contract.PaymentTransactions.Add(payment);
        var agreement = new ContractTerminationRequest
        {
            ContractTerminationRequestId = 21, RequestKind = "Agreement", RequestStatus = "Pending",
            RequestedAt = contract.CreatedAt, RequestedByUserId = 7, Reason = "Hai bên thống nhất dừng hợp đồng",
            SettlementAmount = 401
        };
        contract.TerminationRequests.Add(agreement);
        var decision = new OfftakeTerminationDecision(true, null, 21);

        Assert.Equal(409, (await service.DecideTerminationAsync(contract.B2bcontractId, decision, default)).StatusCode);
        agreement.SettlementAmount = 400;
        Assert.Equal(409, (await service.DecideTerminationAsync(contract.B2bcontractId, decision with { RequestId = 20 }, default)).StatusCode);
        Assert.True((await service.DecideTerminationAsync(contract.B2bcontractId, decision, default)).Success);
        Assert.Equal(409, (await service.DecideTerminationAsync(contract.B2bcontractId, decision, default)).StatusCode);

        Assert.Equal("Terminated", contract.Status);
        Assert.Equal("Approved", agreement.RequestStatus);
        var refund = Assert.Single(agreement.RefundTransactions);
        Assert.Same(payment, refund.PaymentTransaction);
        Assert.Equal(400, refund.Amount);
        Assert.Equal("Pending", refund.RefundStatus);
    }

    [Theory]
    [Trait("UseCase", "UC-WB-07")]
    [InlineData(95, true, "Delivered", 950000)]
    [InlineData(94, true, "PartiallyShipped", null)]
    [InlineData(95, false, "PartiallyShipped", null)]
    public async Task BuyerInspectionBillsAcceptedQuantityOnlyWhenTheDeliveryCanBeSettled(
        int quantity, bool settle, string status, int? invoiceAmount)
    {
        var store = new OfftakeTestStore();
        var service = store.Service();
        Assert.True((await service.ProposeAsync(Proposal() with { Quantity = 100 }, default)).Success);
        var contract = Assert.IsType<B2bcontract>(store.Contract);
        contract.Status = "Active";
        var version = Assert.Single(contract.ContractVersions);
        version.B2bcontract = contract;
        var milestone = Assert.Single(version.ContractMilestones);
        Assert.Single(version.ContractLines).ContractLineId = 40;
        milestone.ContractLineId = 40;
        milestone.DeliveredQuantity = quantity;
        var shipment = new Shipment
        {
            ShipmentId = 30, ShipmentStatus = "InTransit", ShippedAt = contract.CreatedAt,
            ContractMilestone = milestone, SellerOrder = new SellerOrder { Order = new Order() }
        };
        shipment.ShipmentItems.Add(new ShipmentItem
        {
            ShipmentItemId = 31, ShippedQuantity = quantity, ReconciliationStatus = "Pending",
            OrderItemBatchAllocation = new OrderItemBatchAllocation
            {
                OrderItem = new OrderItem { ContractLineId = milestone.ContractLineId, UnitPriceSnapshot = 10000 }
            }
        });
        milestone.Shipments.Add(shipment);
        store.Shipment = shipment;

        var result = await service.InspectAsync(contract.B2bcontractId, shipment.ShipmentId,
            new OfftakeInspectionRequest([new(31, quantity, quantity, "A")], null, null, settle), store, default);

        Assert.True(result.Success, result.Message);
        Assert.Equal(quantity, milestone.AcceptedQuantity);
        Assert.Equal(status, milestone.FulfillmentStatus);
        Assert.Equal((decimal?)invoiceAmount, milestone.Invoices.SingleOrDefault()?.TotalAmount);
    }

    private static OfftakeProposalRequest Proposal() => new(
        Guid.NewGuid(), 1, 2, 10, 10000, new DateOnly(2026, 11, 9),
        new DateOnly(2026, 12, 30), new DateOnly(2026, 12, 25),
        string.Join("\n\n", new[] { 1, 2, 3, 4, 6, 7, 8 }.Select(number => $"Điều {number}: Điều khoản\n  Nội dung {number}")),
        "Thanh toán khi nhận hàng", 10000);
}

internal sealed class OfftakeTestStore : IOfftakeRepository, IUseCaseUnitOfWork,
    ITransaction, IPersistenceErrorClassifier, IActorContext, IFarmerComplaintFiles
{
    public B2bcontract? Contract { get; private set; }
    public int Commits { get; private set; }
    public List<Notification> Notices { get; } = [];
    public long UserId => 9;
    public long? ApprovedBuyerId { get; init; } = 5;
    public bool ProductAvailable { get; init; } = true;
    public Exception? SaveConflict { get; init; }
    public OfftakeTrackingPage TrackingPage { get; init; } = new([], 0, 1, 10, []);
    public OfftakeTrackingDetail? TrackingDetail { get; init; }
    public Shipment? Shipment { get; set; }
    public ContractMilestone? SettlementMilestone { get; set; }
    public bool OpenDeliveryDispute { get; set; }
    public List<AuditLog> DeliveryProposalAudits { get; } = [];
    public (long UserId, bool Orders, OfftakeTrackingQuery Query)? TrackCall { get; private set; }
    public (long UserId, bool Orders, long Id)? DetailCall { get; private set; }

    public OfftakeService Service() => new(this, this, this, this,
        new FakeClock(new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero)),
        new AccountNotificationSettings(null));

    public Task<long?> ApprovedBuyerAsync(long userId, CancellationToken ct) =>
        Task.FromResult(ApprovedBuyerId);

    public IReadOnlyList<OfftakeSeasonCapacity>? Seasons { get; set; }

    public Task<OfftakeProduct?> FindProductAsync(long farmerId, long productId,
        CancellationToken ct) => Task.FromResult<OfftakeProduct?>(
            ProductAvailable ? new(productId, farmerId, "Nhà cung cấp", "Gạo", "Ngũ cốc", "kg", null) { AvailableQuantity = Seasons?.Max(s => s.AvailableQuantity) ?? 1500, MinimumQuantity = 1, EligibleSeasons = Seasons } : null);

    public Task<B2bcontract?> FindSubmissionAsync(long buyerId, string code,
        CancellationToken ct) => Task.FromResult(Contract?.ContractNumber == code ? Contract : null);

    public void Add(B2bcontract contract)
    {
        Assert.Null(Contract);
        contract.B2bcontractId = 10;
        foreach (var line in contract.ContractLines) line.ContractVersion.ContractLines.Add(line);
        foreach (var milestone in contract.ContractMilestones) milestone.ContractVersion.ContractMilestones.Add(milestone);
        Contract = contract;
    }

    public Task<ITransaction> BeginAsync(CancellationToken ct) =>
        Task.FromResult<ITransaction>(this);

    public Task SaveChangesAsync(CancellationToken ct) =>
        SaveConflict is null ? Task.CompletedTask : Task.FromException(SaveConflict);

    public Task CommitAsync(CancellationToken ct)
    {
        Commits++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public bool IsConflict(Exception exception) => ReferenceEquals(exception, SaveConflict);

    public Task<IReadOnlyList<OfftakeProduct>> CatalogAsync(string? keyword, int page,
        CancellationToken ct) => throw new NotSupportedException();

    public Task<B2bcontract?> FindManagedAsync(long buyerId, long contractId,
        CancellationToken ct) => Task.FromResult(Contract?.B2bcontractId == contractId ? Contract : null);

    public Task<IReadOnlyList<AuditLog>> DeliveryProposalHistoryAsync(long contractId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AuditLog>>(DeliveryProposalAudits.ToList());

    public Task<bool> HasOpenDeliveryDisputeAsync(long contractId, long? exceptTicketId, CancellationToken ct) =>
        Task.FromResult(OpenDeliveryDispute);

    public void AddAudit(AuditLog log) => DeliveryProposalAudits.Add(log);

    public Task<bool> HasCommitmentsAsync(long contractId, CancellationToken ct, bool editingRevision = false) =>
        Task.FromResult(false);

    public Task<Shipment?> FindShipmentForInspectionAsync(long buyerId, long contractId, long shipmentId,
        CancellationToken ct) => Task.FromResult(Shipment?.ShipmentId == shipmentId ? Shipment : null);
    public Task<ContractMilestone?> FindMilestoneForSettlementAsync(long buyerId, long contractId,
        long milestoneId, CancellationToken ct) => Task.FromResult(
            Contract?.B2bcontractId == contractId && SettlementMilestone?.ContractMilestoneId == milestoneId
                ? SettlementMilestone : null);
    public Task<DisputeEvidence?> FindContractEvidenceAsync(long buyerUserId, long contractId, long evidenceId,
        CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<OfftakeDiscrepancyReply>> DiscrepancyRepliesAsync(long contractId, long ticketId,
        CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<long>> OfftakeReviewersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<long>>([11]);
    public Task<bool> IsValidOwnedAsync(long actor, string url, CancellationToken ct) =>
        Task.FromResult(actor == UserId && url == "buyer-evidence.pdf");
    public Task<string> SaveAsync(long actor, IFormFile file, CancellationToken ct) => throw new NotSupportedException();
    public string? Resolve(long actor, string url) => throw new NotSupportedException();

    public Task<long> FarmerUserIdAsync(long farmerId, CancellationToken ct) =>
        Task.FromResult(7L);

    public void AddNotification(Notification notification) => Notices.Add(notification);

    public Task<OfftakeTrackingPage> TrackAsync(long userId, bool orders,
        OfftakeTrackingQuery query, CancellationToken ct)
    {
        TrackCall = (userId, orders, query);
        return Task.FromResult(TrackingPage);
    }

    public Task<OfftakeTrackingDetail?> DetailAsync(long userId, bool orders, long id,
        CancellationToken ct)
    {
        DetailCall = (userId, orders, id);
        return Task.FromResult(TrackingDetail);
    }

    public Task<OfftakeTrackingDetail?> FarmerDetailAsync(long userId, long id,
        CancellationToken ct) => throw new NotSupportedException();
}
