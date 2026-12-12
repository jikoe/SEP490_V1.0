using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.DTOs.Payouts;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using AgriSustain.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

/// <summary>Contract cancellation, delivery disputes and Finance settlement for UC-WB-05, UC-WB-07 and UC-FIN-10.</summary>
public sealed partial class OfftakeDisputeSqlTests
{
    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-07")]
    public async Task PartiesDiscussThenBuyerRefersDisputeToSupportUntilResolved()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        var now = fixture.Clock.GetUtcNow().UtcDateTime;

        // Buyer reports a shortage: one DSP case is opened for this shipment and the Farmer owes the next reply.
        var evidence = await Upload(client, $"{url}/evidence");
        using (var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
                   new OfftakeInspectionRequest([new(setup.ItemId, 10, 7)], "Ba kg dập hỏng khi nhận.", [evidence])))
            Assert.True(inspected.IsSuccessStatusCode, await inspected.Content.ReadAsStringAsync());
        var opened = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("Discussing", opened.DisplayStatus);
        Assert.Equal(setup.ShipmentId, opened.ShipmentId);
        Assert.Equal("Farmer", opened.AwaitingParty);
        Assert.Equal(now.AddHours(48), opened.ResponseDueAt);
        var ticketId = opened.Id;
        var buyerEvidence = Assert.Single(opened.Evidence).Id;

        // Only the contract parties can write on the case; a text-only message is kept in the thread.
        client = fixture.As(fixture.OtherBuyerId, "WholesaleBuyer");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Biên bản giao nhận có chữ ký hai bên.", []))).StatusCode);
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("  ", []))).StatusCode);
        using (var sent = await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
                   new OfftakeDisputePartyEvidenceInput("Đề nghị nông dân giao bù 3 kg trong tuần.", null)))
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
        var discussed = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal(["Opening", "Message"], discussed.Messages.Select(m => m.Kind));
        Assert.Equal([buyerEvidence], discussed.Messages[0].EvidenceIds);
        var text = discussed.Messages[1];
        Assert.True(text.FromBuyer);
        Assert.Equal("Đề nghị nông dân giao bù 3 kg trong tuần.", text.Note);
        Assert.Equal(0, text.Files);

        // UC-WB-07: the buyer refers the same DSP to Support, reusing the evidence already on the case.
        var referral = new OfftakeDisputeReferral(setup.ContractId, setup.ShipmentId, "Hai bên chưa thống nhất số lượng.",
            [], [buyerEvidence]);
        using (var referred = await client.PostAsJsonAsync("api/offtake/disputes/referrals", referral))
        {
            var body = await referred.Content.ReadAsStringAsync();
            Assert.True(referred.IsSuccessStatusCode, body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(ticketId, Data(json.RootElement).GetProperty("id").GetInt64());
        }
        using (var again = await client.PostAsJsonAsync("api/offtake/disputes/referrals", referral))
            Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
        var pending = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("PendingReview", pending.DisplayStatus);
        Assert.True(pending.Referred);
        Assert.Equal("Referral", pending.Messages[^1].Kind);
        await using (var db = fixture.Open())
        {
            Assert.Equal(1, await db.DisputeTickets.CountAsync(t => t.ShipmentId == setup.ShipmentId));
            // One referral notice for Support (in-app and email), not repeated by the second referral.
            Assert.Equal(2, await db.Notifications.CountAsync(n => n.UserId == setup.SupportId));
        }

        // Once referred, the parties can no longer settle the quantity between themselves.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(
            $"{url}/shipments/{setup.ShipmentId}/discrepancies/{ticketId}/decision",
            new OfftakeDiscrepancyDecision(true, null, now))).StatusCode);

        // The Farmer answers, Support takes the case and asks the buyer for more evidence (48 hours).
        var farmer = fixture.As(fixture.FarmerId, "Farmer");
        using (var answered = await farmer.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
                   new OfftakeDisputePartyEvidenceInput("Nông dân đã giao đủ 10 kg theo phiếu xuất.", null)))
            Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync());
        var support = fixture.As(setup.SupportId, "CustomerSupport");
        var supportUrl = $"api/support/offtake-delivery-disputes/{ticketId}";
        using (var taken = await support.PostAsync($"{supportUrl}/take", null))
            Assert.True(taken.IsSuccessStatusCode, await taken.Content.ReadAsStringAsync());
        using (var requested = await support.PostAsJsonAsync($"{supportUrl}/evidence-requests",
                   new OfftakeDeliveryEvidenceRequest("WholesaleBuyer", "Gửi ảnh cân hàng lúc nhận.", null)))
            Assert.True(requested.IsSuccessStatusCode, await requested.Content.ReadAsStringAsync());
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var waiting = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("WaitingEvidence", waiting.DisplayStatus);
        Assert.Equal("WholesaleBuyer", waiting.AwaitingParty);
        var request = Assert.Single(waiting.Requests);
        Assert.Equal(("WholesaleBuyer", "Pending", (DateTime?)now.AddHours(48)), (request.Party, request.Status, request.DueAt));
        Assert.True(request.Id > 0);
        Assert.Equal("Gửi ảnh cân hàng lúc nhận.", request.Note);
        Assert.Equal(now, request.RequestedAt);
        var notifications = await client.GetFromJsonAsync<JsonElement>("api/business-notifications");
        Assert.Contains(notifications.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("relatedRecordId").ToString() == setup.ContractId.ToString()
            && item.GetProperty("deliveryDisputeId").ToString() == ticketId.ToString());

        // The requested supplement must carry a file; it goes on the same DSP and reopens the review.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Ảnh cân hàng.", []) { RequestId = request.Id })).StatusCode);
        var scale = await Upload(client, $"{url}/evidence");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Ảnh cân hàng.", [scale]) { RequestId = request.Id + 1 })).StatusCode);
        await fixture.Edit(async db =>
            (await db.DisputeEvidenceRequests.SingleAsync(r => r.EvidenceRequestId == request.Id)).RequestedAt = now.AddHours(-48));
        var expired = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("UnderReview", expired.DisplayStatus);
        Assert.Equal("Expired", Assert.Single(expired.Requests).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Ảnh cân hàng.", [scale]) { RequestId = request.Id })).StatusCode);
        await fixture.Edit(async db =>
            (await db.DisputeEvidenceRequests.SingleAsync(r => r.EvidenceRequestId == request.Id)).RequestedAt = request.RequestedAt);
        using (var supplied = await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
                   new OfftakeDisputePartyEvidenceInput("Ảnh cân hàng lúc nhận.", [scale]) { RequestId = request.Id }))
            Assert.True(supplied.IsSuccessStatusCode, await supplied.Content.ReadAsStringAsync());
        var review = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("UnderReview", review.DisplayStatus);
        Assert.Equal("Answered", Assert.Single(review.Requests).Status);
        Assert.Contains(review.Messages, m => m.FromBuyer && m.Files == 1 && m.EvidenceIds.Count == 1);

        // Support decides; the buyer sees the result and the final quantity per lot, the thread stays readable.
        support = fixture.As(setup.SupportId, "CustomerSupport");
        var version = Data(await support.GetFromJsonAsync<JsonElement>(supportUrl)).GetProperty("version").GetString();
        using (var invalid = await support.PostAsJsonAsync($"{supportUrl}/decision", new OfftakeDeliveryDecision(
                   "Partial", "Chấp nhận 8 kg theo ảnh cân.", version, [new(setup.ItemId, 9, 8)])))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var decided = await support.PostAsJsonAsync($"{supportUrl}/decision", new OfftakeDeliveryDecision(
                   "WholesaleBuyer", "Chấp nhận 8 kg theo ảnh cân.", version, [new(setup.ItemId, 9, 8)])))
            Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());
        await fixture.Edit(db =>
        {
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = "FarmerOfftakeContract", EntityId = setup.ContractId,
                PerformedByUserId = setup.SupportId, Action = "OfftakeDeliveryDecision",
                Reason = "Kết luận của DSP khác.", OccurredAt = now.AddMinutes(1),
                NewValue = JsonSerializer.Serialize(new { Input = new OfftakeDeliveryDecisionAudit(ticketId + 1, "Farmer", []) }),
            });
            return Task.CompletedTask;
        });
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var detail = await Detail(client, url);
        var resolved = detail.Discrepancies.Single();
        Assert.Equal("Resolved", resolved.DisplayStatus);
        Assert.Equal("WholesaleBuyer", resolved.Finding);
        Assert.NotNull(resolved.Decision);
        Assert.Equal(("WholesaleBuyer", "Chấp nhận 8 kg theo ảnh cân.", (DateTime?)now),
            (resolved.Decision.Finding, resolved.Decision.Reason, resolved.Decision.ResolvedAt));
        var decisionLot = Assert.Single(resolved.Decision.Lots);
        Assert.Equal((setup.ItemId, 9m, 8m), (decisionLot.ItemId, decisionLot.Received, decisionLot.Accepted));
        Assert.Null(resolved.AwaitingParty);
        Assert.True(resolved.Messages.Count >= 4);
        var lot = detail.Shipments.Single(s => s.Id == setup.ShipmentId).Items.Single();
        Assert.Equal((9m, 8m), (lot.Received, lot.Accepted));
        await using (var db = fixture.Open())
            Assert.False(await db.RefundTransactions.AnyAsync());
    }

    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-07")]
    [Trait("UseCase", "UC-FIN-10")]
    public async Task BuyerTerminatesImmediatelyAndDepositIsPaidToFarmerAfterDisputeSettles()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        await fixture.Edit(async db =>
        {
            var contract = await db.B2bcontracts.SingleAsync(c => c.B2bcontractId == setup.ContractId);
            contract.DepositAmount = 50000;
            (await db.Users.SingleAsync(u => u.UserId == fixture.BuyerId)).Role = "WholesaleBuyer";
            contract.PaymentTransactions.Add(new PaymentTransaction { PaymentType = "BankTransfer",
                PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded", Amount = 50000,
                TransactionCode = "term-deposit", RequestKey = "term-deposit", GatewayProvider = "Test",
                PaidAt = now, RequestedAt = now });
            db.UserBankAccounts.Add(new UserBankAccount { UserId = fixture.FarmerId, BankCode = "VCB",
                AccountNumber = "9876543210", AccountHolder = "TEST FARMER", IsDefault = true,
                VerificationStatus = "Verified", VerifiedAt = now, CreatedAt = now });
        });
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";

        // An open DSP case holds the payout until the parties agree.
        var evidence = await Upload(client, $"{url}/evidence");
        using (var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
                   new OfftakeInspectionRequest([new(setup.ItemId, 10, 8)], "Hai kg dập hỏng.", [evidence])))
            Assert.True(inspected.IsSuccessStatusCode, await inspected.Content.ReadAsStringAsync());

        // The Farmer answers the shortage before the buyer terminates.
        var ticketId = (await Detail(client, url)).Discrepancies.Single().Id;
        var farmer = fixture.As(fixture.FarmerId, "Farmer");
        var farmerUrl = $"api/farmer/offtake-contracts/{setup.ContractId}";
        using var farmerDetail = JsonDocument.Parse(await farmer.GetStringAsync(farmerUrl));
        using (var replied = await farmer.PostAsJsonAsync($"{farmerUrl}/discrepancy", new ContractDiscrepancyResponseRequest
               {
                   TicketId = ticketId, ShipmentItemId = setup.ItemId, ProposedQuantity = 8,
                   ProposedResolution = "Chấp nhận nghiệm thu 8 kg.", Reason = "Đồng ý số lượng kiểm nhận.",
                   ExpectedVersion = farmerDetail.RootElement.GetProperty("version").GetString()!,
                   RequestKey = Guid.NewGuid().ToString(),
                   Evidence = [await Upload(farmer, "api/farmer/offtake-contracts/evidence")]
               }))
            Assert.True(replied.IsSuccessStatusCode, await replied.Content.ReadAsStringAsync());
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");

        // UC-WB-07: termination needs a reason and takes effect at once, without the Farmer's approval.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{url}/termination",
            new OfftakeBuyerTerminationRequest("Immediate", " ", null, null, null))).StatusCode);
        using (var terminated = await client.PostAsJsonAsync($"{url}/termination",
                   new OfftakeBuyerTerminationRequest("Immediate", "Đổi kế hoạch thu mua.", null, null, null)))
            Assert.True(terminated.IsSuccessStatusCode, await terminated.Content.ReadAsStringAsync());
        await using (var db = fixture.Open())
        {
            Assert.Equal("Terminated", (await db.B2bcontracts.AsNoTracking()
                .SingleAsync(c => c.B2bcontractId == setup.ContractId)).Status);
            Assert.False(await db.RefundTransactions.AnyAsync());
        }

        // The buyer accepts the reply: the last open case is settled and the payout is issued once.
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var reply = (await Detail(client, url)).Discrepancies.Single().Replies.First();
        using (var decided = await client.PostAsJsonAsync(
                   $"{url}/shipments/{setup.ShipmentId}/discrepancies/{ticketId}/decision",
                   new OfftakeDiscrepancyDecision(true, null, reply.At)))
            Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        long payoutId;
        await using (var db = fixture.Open())
        {
            var payout = await db.RefundTransactions.AsNoTracking().SingleAsync();
            Assert.StartsWith(RefundTransaction.FarmerPayoutKeyPrefix, payout.RequestKey);
            Assert.Equal(50000, payout.Amount);
            Assert.Equal("Pending", payout.RefundStatus);
            payoutId = payout.RefundTransactionId;
        }

        // UC-FIN-10: only the beneficiary (the Farmer) sees and confirms the receiving account.
        var buyerList = await client.GetFromJsonAsync<JsonElement>($"api/b2b/offtake-refunds?contractId={setup.ContractId}");
        Assert.Empty(Data(buyerList).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync($"api/b2b/offtake-refunds/{payoutId}/confirm-account", null)).StatusCode);
        farmer = fixture.As(fixture.FarmerId, "Farmer");
        var farmerList = await farmer.GetFromJsonAsync<JsonElement>("api/farmer/offtake-deposit-payouts");
        var row = Assert.Single(Data(farmerList).GetProperty("items").EnumerateArray());
        Assert.True(row.GetProperty("capabilities").GetProperty("confirmRefundAccount").GetBoolean());
        using (var confirmed = await farmer.PostAsync($"api/farmer/offtake-deposit-payouts/{payoutId}/confirm-account", null))
            Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        await using (var db = fixture.Open())
        {
            var payout = await db.RefundTransactions.AsNoTracking().SingleAsync();
            Assert.Equal("9876543210", payout.ReceiverAccountNumber);
        }
    }

    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-07")]
    [Trait("UseCase", "UC-FIN-10")]
    public async Task SupportDecisionReleasesHeldFarmerPayoutOnceAfterBuyerTermination()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        await fixture.Edit(async db =>
        {
            var contract = await db.B2bcontracts.SingleAsync(c => c.B2bcontractId == setup.ContractId);
            contract.DepositAmount = 50000;
            (await db.Users.SingleAsync(u => u.UserId == fixture.BuyerId)).Role = "WholesaleBuyer";
            contract.PaymentTransactions.Add(new PaymentTransaction { PaymentType = "BankTransfer",
                PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded", Amount = 50000,
                TransactionCode = "held-deposit", RequestKey = "held-deposit", GatewayProvider = "Test",
                PaidAt = now, RequestedAt = now });
        });
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";

        // A shortage is referred to Support, then the buyer terminates: the deposit payout waits for the DSP.
        var evidence = await Upload(client, $"{url}/evidence");
        using (var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
                   new OfftakeInspectionRequest([new(setup.ItemId, 10, 6)], "Bốn kg không đạt chất lượng.", [evidence])))
            Assert.True(inspected.IsSuccessStatusCode, await inspected.Content.ReadAsStringAsync());
        var ticketId = (await Detail(client, url)).Discrepancies.Single().Id;
        var reused = (await Detail(client, url)).Discrepancies.Single().Evidence.Single().Id;
        using (var referred = await client.PostAsJsonAsync("api/offtake/disputes/referrals",
                   new OfftakeDisputeReferral(setup.ContractId, setup.ShipmentId, "Đề nghị Support xác minh.", [], [reused])))
            Assert.True(referred.IsSuccessStatusCode, await referred.Content.ReadAsStringAsync());
        using (var terminated = await client.PostAsJsonAsync($"{url}/termination",
                   new OfftakeBuyerTerminationRequest("Unilateral", "Đổi kế hoạch thu mua.", null, null, null)))
            Assert.True(terminated.IsSuccessStatusCode, await terminated.Content.ReadAsStringAsync());
        await ApplyWorker(fixture);
        await using (var db = fixture.Open())
        {
            Assert.False(await db.RefundTransactions.AnyAsync());
            Assert.Null((await db.ContractTerminationRequests.AsNoTracking().SingleAsync()).SettlementAmount);
        }

        // The Farmer answers and Support decides; the next worker run issues the payout exactly once.
        var farmer = fixture.As(fixture.FarmerId, "Farmer");
        using (var answered = await farmer.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
                   new OfftakeDisputePartyEvidenceInput("Hàng đạt chuẩn khi xuất kho.", null)))
            Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync());
        var support = fixture.As(setup.SupportId, "CustomerSupport");
        var supportUrl = $"api/support/offtake-delivery-disputes/{ticketId}";
        using (var taken = await support.PostAsync($"{supportUrl}/take", null))
            Assert.True(taken.IsSuccessStatusCode, await taken.Content.ReadAsStringAsync());
        support = fixture.As(setup.SupportId, "CustomerSupport");
        var version = Data(await support.GetFromJsonAsync<JsonElement>(supportUrl)).GetProperty("version").GetString();
        using (var decided = await support.PostAsJsonAsync($"{supportUrl}/decision", new OfftakeDeliveryDecision(
                   "WholesaleBuyer", "Ảnh chụp cho thấy 4 kg hư hỏng.", version, [new(setup.ItemId, 10, 6)])))
            Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        await ApplyWorker(fixture);
        await ApplyWorker(fixture);
        await using (var db = fixture.Open())
        {
            var payout = await db.RefundTransactions.AsNoTracking().SingleAsync();
            Assert.StartsWith(RefundTransaction.FarmerPayoutKeyPrefix, payout.RequestKey);
            Assert.Equal(50000, payout.Amount);
            Assert.Equal(50000, (await db.ContractTerminationRequests.AsNoTracking().SingleAsync()).SettlementAmount);
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == fixture.FarmerId
                && n.Content.Contains(OfftakeWorkflowMessages.FarmerPayoutReady)));
        }
    }

    // UC-FIN-10: the background worker resumes the held deposit settlement.
    private static async Task ApplyWorker(CommerceDatabase fixture)
    {
        var method = typeof(AgriSustain.Infrastructure.BackgroundWorkers.OfftakeContractNotificationWorker)
            .GetMethod("ApplyDeadlinesAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        await using var db = fixture.Open();
        await (Task)method.Invoke(null, [db, fixture.Clock.GetUtcNow().UtcDateTime, CancellationToken.None, false])!;
    }

    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-05")]
    [Trait("UseCase", "UC-FIN-10")]
    public async Task BuyerCancelsAwaitingDepositAndPartialDepositIsRefunded()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        await fixture.Edit(async db =>
        {
            var contract = await db.B2bcontracts.SingleAsync(c => c.B2bcontractId == setup.ContractId);
            contract.Status = "AwaitingDeposit";
            contract.DepositAmount = 50000;
            contract.DepositDueAtUtc = now.AddDays(2);
            contract.PaymentTransactions.Add(new PaymentTransaction { PaymentType = "BankTransfer",
                PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded", Amount = 20000,
                TransactionCode = "partial-deposit", RequestKey = "partial-deposit", GatewayProvider = "Test",
                PaidAt = now, RequestedAt = now });
        });
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        Assert.True((await Detail(client, url)).CanWithdraw);

        // UC-WB-05: a submitted contract needs a reason; the partial deposit goes back to the buyer.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{url}/cancellation",
            new OfftakeCancelRequest(" "))).StatusCode);
        using (var cancelled = await client.PostAsJsonAsync($"{url}/cancellation",
                   new OfftakeCancelRequest("Nhu cầu thu mua thay đổi.")))
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());

        await using var db = fixture.Open();
        var saved = await db.B2bcontracts.AsNoTracking().SingleAsync(c => c.B2bcontractId == setup.ContractId);
        Assert.Equal("Cancelled", saved.Status);
        Assert.Equal("BuyerCancelled", saved.CancellationReason);
        var refund = await db.RefundTransactions.AsNoTracking().SingleAsync();
        Assert.Equal(20000, refund.Amount);
        Assert.StartsWith("OFD:", refund.RequestKey);
        Assert.False(refund.PaysFarmer);
    }

    [Fact]
    [Trait("UseCase", "UC-FIN-10")]
    public void FinanceQueryIncludesShortageSurplusWithoutATerminationRequest()
    {
        var options = new DbContextOptionsBuilder<AgriSustainContext>()
            .UseSqlServer("Server=localhost;Database=SqlTranslationOnly;Integrated Security=True").Options;
        using var db = new AgriSustainContext(options);
        var sql = new OfftakeDepositRefundRepository(db).Requests().ToQueryString();
        Assert.Contains("OR [r].[RequestKey] LIKE 'OFS:%'", sql);
    }

    [CommerceSqlTheory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("UseCase", "UC-FIN-10")]
    public async Task FinanceCanReconcileShortageSurplusRefund(bool matchingDebit)
    {
        await using var fixture = await CommerceDatabase.Create(payoutGateway: new ShortageRefundGateway(matchingDebit));
        var setup = await ArrangeShippedContract(fixture);
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var finance = new User
        {
            Username = "finance-ofs", Email = "finance-ofs@example.test", FullName = "Finance",
            PasswordHash = "test-only", Role = "FinanceStaff", Status = "Active", IsEmailVerified = true
        };
        var payment = new PaymentTransaction
        {
            B2bcontractId = setup.ContractId, PaymentType = "BankTransfer", PaymentPurpose = "ContractDeposit",
            PaymentStatus = "Succeeded", Amount = 20000, TransactionCode = "shortage-deposit",
            RequestKey = "shortage-deposit", GatewayProvider = "Test", PaidAt = now, RequestedAt = now
        };
        await fixture.Edit(async db =>
        {
            db.Users.Add(finance);
            db.PaymentTransactions.Add(payment);
            var buyer = await db.Users.SingleAsync(u => u.UserId == fixture.BuyerId);
            buyer.Role = "WholesaleBuyer";
            var bank = await db.UserBankAccounts.SingleAsync(a => a.UserId == fixture.BuyerId);
            bank.VerificationStatus = "Verified";
        });
        var refund = new RefundTransaction
        {
            PaymentTransactionId = payment.PaymentTransactionId, ProcessedByUserId = fixture.BuyerId,
            RefundCode = $"OFS-{setup.ContractId}-{payment.PaymentTransactionId}",
            RequestKey = $"OFS:{setup.ContractId}:{payment.PaymentTransactionId}",
            Reason = "Hoàn cọc dư sau khi chốt giao thiếu.", Amount = 5000,
            RefundStatus = RefundTransaction.StatusPending
        };
        await fixture.Edit(db => { db.RefundTransactions.Add(refund); return Task.CompletedTask; });

        const string path = "api/finance/offtake-refunds";
        var financeClient = fixture.As(finance.UserId, "FinanceStaff");
        var list = Data(await financeClient.GetFromJsonAsync<JsonElement>($"{path}?keyword=OFS-"));
        Assert.Equal(refund.RefundCode, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        var detailUrl = $"{path}/{refund.RefundTransactionId}";
        var detail = Data(await financeClient.GetFromJsonAsync<JsonElement>(detailUrl));
        Assert.Equal("ShortageSurplus", detail.GetProperty("source").GetString());
        Assert.Equal("WholesaleBuyer", detail.GetProperty("beneficiary").GetString());

        var buyerClient = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        using (var confirmed = await buyerClient.PostAsync($"api/b2b/offtake-refunds/{refund.RefundTransactionId}/confirm-account", null))
            Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        financeClient = fixture.As(finance.UserId, "FinanceStaff");
        using (var opened = await financeClient.PostAsync($"{detailUrl}/qr", null))
            Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync());
        var beforeCheck = Data(await financeClient.GetFromJsonAsync<JsonElement>(detailUrl));
        using (var checkedTransfer = await financeClient.PostAsync($"{detailUrl}/check", null))
            Assert.True(checkedTransfer.IsSuccessStatusCode, await checkedTransfer.Content.ReadAsStringAsync());

        await using var saved = fixture.Open();
        var processed = await saved.RefundTransactions.SingleAsync(r => r.RefundTransactionId == refund.RefundTransactionId);
        Assert.Equal(matchingDebit ? RefundTransaction.StatusCompleted : RefundTransaction.StatusNeedsReconciliation,
            processed.RefundStatus);
        if (matchingDebit) Assert.Equal("OFS-BANK-REF", processed.GatewayReference);
        else
        {
            Assert.Null(processed.GatewayReference);
            var reopened = Data(await financeClient.GetFromJsonAsync<JsonElement>(detailUrl));
            Assert.Equal(beforeCheck.GetProperty("transfer").GetRawText(), reopened.GetProperty("transfer").GetRawText());
            Assert.Equal(1, await saved.AuditLogs.CountAsync(a => a.EntityType == "OfftakeDepositRefund"
                && a.EntityId == refund.RefundTransactionId && a.Action == "OpenRefundQr"));
        }
        Assert.Null(await new RefundRepository(saved).GetForProcessingAsync(refund.RefundTransactionId, default));
    }

    private sealed class ShortageRefundGateway(bool matchingDebit) : IPayoutGateway
    {
        public PayoutTransferPlan CreateQr(FarmerPayout payout) =>
            new(payout.PayoutCode, "VCB", "Vietcombank", "1234567890", payout.RecipientBankCode!,
                payout.RecipientAccountNumber!, payout.NetAmount, default, "https://example.test/qr");

        public bool AuthenticateWebhook(string authorization, string alternateKey) => false;

        public Task<PayoutGatewayLookup> GetTransferStatusAsync(PayoutTransferPlan plan, CancellationToken ct) =>
            Task.FromResult(new PayoutGatewayLookup(matchingDebit
                ? [new("ofs-transfer", plan.SourceBankCode, plan.SourceAccountNumber, plan.Amount,
                    plan.OpenedAt, plan.OperationKey, "OFS-BANK-REF", "{}")] : [], true, null));
    }

    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-07")]
    public async Task BuyerWithdrawsOwnLegacyViolationRequest()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        var request = new ContractTerminationRequest
        {
            B2bcontractId = setup.ContractId, RequestedByUserId = fixture.BuyerId,
            RequestKind = "Violation", RequestStatus = "PendingReview",
            Reason = "Nông dân giao thiếu nhiều đợt liên tiếp.", RequestedAt = fixture.Clock.GetUtcNow().UtcDateTime
        };
        await fixture.Edit(db =>
        {
            db.ContractTerminationRequests.Add(request);
            return Task.CompletedTask;
        });

        var withdrawal = new OfftakeTerminationCancel(request.ContractTerminationRequestId);
        using (var cancelled = await client.PostAsJsonAsync($"{url}/termination/cancel", withdrawal))
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync($"{url}/termination/cancel", withdrawal)).StatusCode);

        await using var db = fixture.Open();
        Assert.Equal("Cancelled", (await db.ContractTerminationRequests.AsNoTracking()
            .SingleAsync(r => r.B2bcontractId == setup.ContractId)).RequestStatus);
        Assert.Equal("Active", (await db.B2bcontracts.AsNoTracking()
            .SingleAsync(c => c.B2bcontractId == setup.ContractId)).Status);
    }

    private sealed record Setup(long ContractId, long ShipmentId, long ItemId, long MilestoneId, long SupportId);

    [CommerceSqlFact]
    [Trait("UseCase", "UC-WB-07")]
    public async Task BuyerCannotInspectLotShippedAfterContractExpiry()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        // The contract is valid for 60 days; this lot left the farm one day after that.
        await fixture.Edit(async db =>
        {
            var shipment = await db.Shipments.SingleAsync(x => x.ShipmentId == setup.ShipmentId);
            shipment.ShippedAt = fixture.Clock.GetUtcNow().UtcDateTime.AddDays(61);
        });
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";

        Assert.False(Assert.Single((await Detail(client, url)).Shipments).CanInspect);
        using var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
            new OfftakeInspectionRequest([new(setup.ItemId, 10, 10, "Loại A")], null, null));
        Assert.Equal(HttpStatusCode.Conflict, inspected.StatusCode);
        await using var db = fixture.Open();
        Assert.Null((await db.ShipmentItems.SingleAsync(x => x.ShipmentItemId == setup.ItemId)).ReceivedQuantity);
    }

    private static async Task<OfftakeTrackingDetail> Detail(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<Result<OfftakeTrackingDetail>>(body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Data!;
    }

    private static JsonElement Data(JsonElement root) => root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("data", out var data) ? data : root;

    private static async Task<string> Upload(HttpClient client, string endpoint)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("%PDF-1.4"u8.ToArray()), "file", "sample.pdf");
        using var response = await client.PostAsync(endpoint, form);
        var content = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, content);
        using var json = JsonDocument.Parse(content);
        var root = json.RootElement;
        return (root.TryGetProperty("data", out var data) ? data : root).GetProperty("url").GetString()!;
    }

    private static async Task<Setup> ArrangeShippedContract(CommerceDatabase fixture)
    {
        await using var db = fixture.Open();
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var batch = await db.HarvestBatches.Include(b => b.CropSeason).SingleAsync(b => b.HarvestBatchId == fixture.BatchId);
        var buyer = new WholesaleBuyerProfile
        {
            UserId = fixture.BuyerId, CompanyName = "Buyer Co", TaxCode = "0123456789",
            RepresentativeName = "Buyer", BusinessAddress = "Test address", VerificationStatus = "Approved"
        };
        db.WholesaleBuyerProfiles.Add(buyer);
        db.WholesaleBuyerProfiles.Add(new WholesaleBuyerProfile
        {
            UserId = fixture.OtherBuyerId, CompanyName = "Other Co", TaxCode = "0987654321",
            RepresentativeName = "Other", BusinessAddress = "Other address", VerificationStatus = "Approved"
        });
        var support = new User
        {
            Username = "cs-dispute", Email = "cs-dispute@example.test", FullName = "Support Dispute",
            PasswordHash = "test-only", Role = "CustomerSupport", Status = "Active", IsEmailVerified = true
        };
        db.Users.Add(support);
        var contract = new B2bcontract
        {
            WholesaleBuyerProfile = buyer, FarmerProfileId = batch.CropSeason.FarmerProfileId, ContractNumber = "OFTC-DISPUTE",
            Status = "Active", DigitalSignatureStatus = "FullySigned", SignedDate = now.AddMinutes(-1), CurrentVersionNo = 1,
            ValidFrom = DateOnly.FromDateTime(now.AddDays(-10)), ValidUntil = DateOnly.FromDateTime(now.AddDays(60)), CreatedAt = now
        };
        var version = new ContractVersion
        {
            VersionNo = 1, ProposedByUserId = fixture.BuyerId, TermsAndConditions = "Điều khoản", VersionStatus = "Signed"
        };
        var line = new ContractLine
        {
            B2bcontract = contract, ProductId = fixture.ProductId, CropSeasonId = batch.CropSeasonId,
            UnitSnapshot = "kg", PriceType = "Fixed", CommittedQuantity = 10, AgreedPrice = 25000
        };
        version.ContractLines.Add(line);
        foreach (var (role, user) in new[] { ("Farmer", fixture.FarmerId), ("WholesaleBuyer", fixture.BuyerId) })
        {
            version.ContractSignatures.Add(new()
            {
                PartyRole = role, SignedByUserId = user, ConfirmationMethod = "InSystem",
                ConfirmationStatus = "Confirmed", ConfirmedAt = now.AddMinutes(-1)
            });
        }
        var milestone = new ContractMilestone
        {
            B2bcontract = contract, ContractLine = line, MilestoneTitle = "Giao theo hợp đồng", MilestoneType = "DeliveryAndPayment",
            DueDate = DateOnly.FromDateTime(now.AddDays(5)), DeliveryQuantity = 10, DeliveredQuantity = 10, Amount = 250000,
            FulfillmentStatus = "Shipped", PaymentStatus = "Unpaid"
        };
        version.ContractMilestones.Add(milestone);
        contract.ContractVersions.Add(version);
        var order = new Order
        {
            BuyerUserId = fixture.BuyerId, OrderCode = "OFT-DISPUTE", OrderType = "Wholesale", OrderDate = now,
            ShippingAddress = "Test address", RecipientNameSnapshot = "Buyer", RecipientPhoneSnapshot = "0900000000",
            OrderStatus = "Shipping", CheckoutRequestKey = "offtake-dispute", TotalAmount = 250000, FinalAmount = 250000
        };
        var seller = new SellerOrder
        {
            Order = order, FarmerProfileId = batch.CropSeason.FarmerProfileId, SellerOrderCode = "OFT-DISPUTE-1",
            Status = "Shipping", Subtotal = 250000, FinalAmount = 250000
        };
        var orderItem = new OrderItem
        {
            ProductId = fixture.ProductId, ContractLine = line, ProductNameSnapshot = "Tomato", UnitSnapshot = "kg",
            Quantity = 10, UnitPriceSnapshot = 25000, SubTotal = 250000, ItemStatus = "Shipping"
        };
        seller.OrderItems.Add(orderItem);
        var shipment = new Shipment { ContractMilestone = milestone, ShipmentStatus = "InTransit", ShippedAt = now };
        var item = new ShipmentItem
        {
            OrderItemBatchAllocation = new OrderItemBatchAllocation
            {
                OrderItem = orderItem, HarvestBatchId = fixture.BatchId, AllocationSequence = 1,
                AllocatedQuantity = 10, AllocationStatus = "Shipped", ReservedAt = now
            },
            ShippedQuantity = 10, ReconciliationStatus = "Pending"
        };
        shipment.ShipmentItems.Add(item);
        seller.Shipments.Add(shipment);
        contract.SellerOrders.Add(seller);
        db.B2bcontracts.Add(contract);
        await db.SaveChangesAsync();
        return new(contract.B2bcontractId, shipment.ShipmentId, item.ShipmentItemId, milestone.ContractMilestoneId, support.UserId);
    }
}
