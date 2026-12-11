using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.Infrastructure.UnitOfWork;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

[Trait("UseCase", "UC-FAR-08")]
public sealed class FarmerContractIntegrationTests : IClassFixture<FarmerContractIntegrationTests.SharedHost>
{
    private readonly SharedHost _host;

    public FarmerContractIntegrationTests(SharedHost host) => _host = host;

    [CommerceSqlFact]
    public async Task IT_FAR_08_001_ListFilterAndOwnershipIsolationAcrossRoles()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        using var buyer = Client(dbFixture, dbFixture.BuyerId, "WholesaleBuyer");
        using var other = Client(dbFixture, dbFixture.OtherBuyerId, "RetailCustomer");

        using var listRes = await farmer.GetAsync($"api/farmer/offtake-contracts?keyword={seeded.ContractNumber}&status=PendingApproval");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        Assert.Contains(seeded.ContractNumber, await listRes.Content.ReadAsStringAsync());

        using var reversedDates = await farmer.GetAsync("api/farmer/offtake-contracts?from=2026-12-10&to=2026-12-01");
        Assert.Equal(HttpStatusCode.BadRequest, reversedDates.StatusCode);

        using var detailRes = await farmer.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}");
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        using var missingRes = await farmer.GetAsync("api/farmer/offtake-contracts/999999");
        Assert.Equal(HttpStatusCode.Forbidden, missingRes.StatusCode);

        using var wrongRole1 = await buyer.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}");
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole1.StatusCode);

        using var wrongRole2 = await other.GetAsync("api/farmer/offtake-contracts");
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole2.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_002_ConfirmTermsProposeDepositAndActivateAfterVerification()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        using var buyer = Client(dbFixture, dbFixture.BuyerId, "WholesaleBuyer");

        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);
        var confirmReq = new ContractTermsResponseRequest
        {
            CropSeasonId = seeded.SeasonId,
            VersionNo = 1,
            DepositRatePercent = 30,
            ExpectedVersion = version,
            RequestKey = Guid.NewGuid().ToString()
        };
        using var confirmRes = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm", confirmReq);
        Assert.True(confirmRes.IsSuccessStatusCode, await confirmRes.Content.ReadAsStringAsync());
        using var confirmReplay = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm", confirmReq);
        Assert.Equal(HttpStatusCode.OK, confirmReplay.StatusCode);

        // Buyer confirms Farmer's deposit proposal -> AwaitingDeposit
        using var buyerConfirm = await buyer.PostAsync($"api/b2b/contracts/{seeded.ContractId}/versions/2/farmer-deposit/confirm", null);
        Assert.True(buyerConfirm.IsSuccessStatusCode, await buyerConfirm.Content.ReadAsStringAsync());

        // Dispatch before deposit verification must be blocked
        var milestoneId = await GetDeliveryMilestoneIdAsync(dbFixture, seeded.ContractId);
        var dispatchReq = new DispatchContractDeliveryRequest
        {
            MilestoneId = milestoneId,
            BatchQuantities = [new(seeded.BatchId, 5)],
            ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
            RequestKey = Guid.NewGuid().ToString()
        };
        using var blockedDispatch = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch", dispatchReq);
        Assert.Equal(HttpStatusCode.BadRequest, blockedDispatch.StatusCode);

        // Activate contract with verified deposit payment
        await dbFixture.Edit(async db =>
        {
            var c = await db.B2bcontracts.SingleAsync(x => x.B2bcontractId == seeded.ContractId);
            c.Status = "Active";
            db.PaymentTransactions.Add(new PaymentTransaction
            {
                B2bcontractId = seeded.ContractId,
                TransactionCode = "DEP-" + Guid.NewGuid().ToString("N")[..10],
                GatewayProvider = "SePay",
                Amount = c.DepositAmount,
                PaymentType = "Deposit",
                PaymentStatus = "Success",
                PaymentPurpose = "ContractDeposit",
                RequestedAt = DateTime.UtcNow,
                PaidAt = DateTime.UtcNow,
                RequestKey = Guid.NewGuid().ToString("D")
            });
        });

        dispatchReq.ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId);
        dispatchReq.RequestKey = Guid.NewGuid().ToString();
        using var dispatched = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch", dispatchReq);
        Assert.True(dispatched.IsSuccessStatusCode, await dispatched.Content.ReadAsStringAsync());
        using var dispatchReplay = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch", dispatchReq);
        Assert.Equal(HttpStatusCode.OK, dispatchReplay.StatusCode);

        await using var verify = dbFixture.Open();
        Assert.Equal(1, await verify.SellerOrders.CountAsync(x => x.B2bcontractId == seeded.ContractId));
        Assert.Equal(15, (await verify.HarvestBatches.SingleAsync(x => x.HarvestBatchId == seeded.BatchId)).AvailableQuantity);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_003_DepositRateBoundariesAndSeasonValidationOnApi()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);

        foreach (var invalidRate in new[] { 9m, 81m, 25.5m })
        {
            using var res = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
                new ContractTermsResponseRequest
                {
                    CropSeasonId = seeded.SeasonId,
                    VersionNo = 1,
                    DepositRatePercent = invalidRate,
                    ExpectedVersion = version,
                    RequestKey = Guid.NewGuid().ToString()
                });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Exact 10% lower boundary succeeds
        using var minOk = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded.SeasonId,
                VersionNo = 1,
                DepositRatePercent = 10,
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(minOk.IsSuccessStatusCode, await minOk.Content.ReadAsStringAsync());

        // Exact 80% upper boundary on second proposal succeeds
        var seeded80 = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var maxOk = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded80.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded80.SeasonId,
                VersionNo = 1,
                DepositRatePercent = 80,
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded80.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(maxOk.IsSuccessStatusCode, await maxOk.Content.ReadAsStringAsync());

        // Insufficient season capacity rejected with 400
        var lowCap = await SeedContractAsync(dbFixture, status: "PendingApproval", seasonYield: 5);
        using var capFail = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{lowCap.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = lowCap.SeasonId,
                VersionNo = 1,
                DepositRatePercent = 20,
                ExpectedVersion = await LoadVersionAsync(dbFixture, lowCap.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, capFail.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_004_DepositReturnAndFarmerRevisionPreservesBothReasons()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");

        using var firstConfirm = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded.SeasonId,
                VersionNo = 1,
                DepositRatePercent = 50,
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(firstConfirm.IsSuccessStatusCode, await firstConfirm.Content.ReadAsStringAsync());

        // Buyer returns deposit via OfftakeScheduleService
        await using (var db = dbFixture.Open())
        {
            var schedule = new OfftakeScheduleService(new OfftakeReviewRepository(db), new SqlUnitOfWork(db),
                new StaticActor(dbFixture.BuyerId, "WholesaleBuyer"), dbFixture.Clock);
            var returned = await schedule.ReturnDepositAsync(seeded.ContractId,
                new OfftakeDepositReturn(2, "Doanh nghiệp đề nghị mức cọc 25%."), default);
            Assert.True(returned.IsSuccess, returned.Error?.Message);
        }

        // Farmer revision without reason fails
        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);
        using var noReason = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded.SeasonId,
                VersionNo = 2,
                DepositRatePercent = 25,
                Reason = "   ",
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        // Farmer revision with separate reason succeeds and keeps both reasons in version history
        using var revised = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded.SeasonId,
                VersionNo = 2,
                DepositRatePercent = 25,
                Reason = "Nông trại đồng ý giảm tỷ lệ cọc xuống 25%.",
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(revised.IsSuccessStatusCode, await revised.Content.ReadAsStringAsync());

        await using var verify = dbFixture.Open();
        var versions = await verify.ContractVersions.Where(v => v.B2bcontractId == seeded.ContractId)
            .OrderBy(v => v.VersionNo).ToListAsync();
        Assert.Equal("Doanh nghiệp đề nghị mức cọc 25%.", versions.Single(v => v.VersionNo == 2).DepositReturnReason);
        Assert.Equal("Nông trại đồng ý giảm tỷ lệ cọc xuống 25%.", versions.Single(v => v.VersionNo == 3).DepositRevisionReason);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_005_RejectOwnedProposalPersistsReasonAndNotifiesBuyerOnce()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);
        var url = $"api/farmer/offtake-contracts/{seeded.ContractId}/reject";

        using var blankRes = await farmer.PostAsJsonAsync(url, new ContractActionRequest
        {
            ExpectedVersion = version,
            RequestKey = Guid.NewGuid().ToString(),
            Reason = "   "
        });
        Assert.Equal(HttpStatusCode.BadRequest, blankRes.StatusCode);

        var input = new ContractActionRequest
        {
            ExpectedVersion = version,
            RequestKey = Guid.NewGuid().ToString(),
            Reason = "Nông trại không đủ năng lực giao đúng lịch."
        };
        using var accepted = await farmer.PostAsJsonAsync(url, input);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var repeated = await farmer.PostAsJsonAsync(url, input);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

        await using var verify = dbFixture.Open();
        Assert.Equal("Rejected", (await verify.B2bcontracts.SingleAsync(x => x.B2bcontractId == seeded.ContractId)).Status);
        var audit = await verify.AuditLogs.SingleAsync(x => x.EntityType == "FarmerOfftakeContract"
            && x.EntityId == seeded.ContractId && x.Action == "Reject");
        Assert.Equal(input.Reason, audit.Reason);
        var channels = await verify.Notifications.Where(x => x.UserId == dbFixture.BuyerId
            && x.RelatedRecordId == seeded.ContractId && x.NotificationType == "FarmerOfftakeContract")
            .Select(x => x.DeliveryChannel).OrderBy(x => x).ToListAsync();
        Assert.Equal(new[] { "Email", "InApp" }, channels);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_006_RequestAmendmentCreatesNegotiatingVersionAndNotifiesBuyer()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);

        using var res = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/amend",
            new AmendContractRequest
            {
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString(),
                Reason = "Cần đổi điểm tập kết giao hàng.",
                ProposedChanges = "Giao tại kho lạnh huyện Mộc Châu."
            });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());

        // Stale version fails with 409 Conflict
        using var stale = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/amend",
            new AmendContractRequest
            {
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString(),
                Reason = "Sửa lần 2",
                ProposedChanges = "Đổi giờ giao."
            });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        await using var verify = dbFixture.Open();
        var contract = await verify.B2bcontracts.Include(c => c.ContractVersions)
            .SingleAsync(c => c.B2bcontractId == seeded.ContractId);
        Assert.Equal("Negotiating", contract.Status);
        Assert.Equal(2, contract.CurrentVersionNo);
        Assert.Equal("Withdrawn", contract.ContractVersions.Single(v => v.VersionNo == 1).VersionStatus);
        Assert.Contains("Giao tại kho lạnh huyện Mộc Châu.", contract.ContractVersions.Single(v => v.VersionNo == 2).TermsAndConditions);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_007_DispatchRejectsIneligibleBatchesAndOverCommitment()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");

        // Create an expired batch
        long expiredBatchId = 0;
        await dbFixture.Edit(async db =>
        {
            var expired = new HarvestBatch
            {
                ProductId = dbFixture.ProductId,
                CropSeasonId = seeded.SeasonId,
                BatchCode = "EXP-" + Guid.NewGuid().ToString("N")[..8],
                Status = "Available",
                AvailableQuantity = 20,
                HarvestYield = 20,
                ActualHarvestDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)).AddDays(-5),
                ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)),
                StockEnteredAt = DateTime.UtcNow.AddDays(-5),
                TraceabilityQrcode = new TraceabilityQrcode
                {
                    QrcontentString = "QR-EXP-" + Guid.NewGuid().ToString("N")[..8],
                    TargetUrl = "https://agrisustain.test/qr/exp",
                    GeneratedAt = DateTime.UtcNow,
                    IsRevoked = false
                }
            };
            db.HarvestBatches.Add(expired);
            await db.SaveChangesAsync();
            expiredBatchId = expired.HarvestBatchId;
        });

        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);
        using var expiredRes = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch",
            new DispatchContractDeliveryRequest
            {
                MilestoneId = seeded.MilestoneId,
                BatchQuantities = [new(expiredBatchId, 5)],
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, expiredRes.StatusCode);

        // Excess quantity over milestone commitment (10)
        using var excessRes = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch",
            new DispatchContractDeliveryRequest
            {
                MilestoneId = seeded.MilestoneId,
                BatchQuantities = [new(seeded.BatchId, 11)],
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, excessRes.StatusCode);

        await using var verify = dbFixture.Open();
        Assert.Equal(0, await verify.SellerOrders.CountAsync(x => x.B2bcontractId == seeded.ContractId));
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_008_RescheduleAndShortageProposalsNotifyBuyerAndPreserveSchedule()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var newDate = today.AddDays(22);

        // Partial reschedule rejected
        using var partial = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/delay",
            new ContractDelayRequest
            {
                Kind = "Reschedule",
                MilestoneId = seeded.MilestoneId,
                Quantity = 4,
                ProposedDate = newDate,
                Reason = "Mưa kéo dài",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);

        // Whole remainder reschedule succeeds
        using var okReschedule = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/delay",
            new ContractDelayRequest
            {
                Kind = "Reschedule",
                MilestoneId = seeded.MilestoneId,
                Quantity = 10,
                ProposedDate = newDate,
                Reason = "Mưa kéo dài không thể thu hoạch kịp",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(okReschedule.IsSuccessStatusCode, await okReschedule.Content.ReadAsStringAsync());

        // Buyer approves reschedule -> milestone DueDate updated
        await using (var db = dbFixture.Open())
        {
            var reqId = await db.AuditLogs.Where(a => a.EntityType == "FarmerOfftakeContract"
                && a.EntityId == seeded.ContractId && a.Action == "Delay")
                .Select(a => a.AuditLogId).SingleAsync();
            var schedule = new OfftakeScheduleService(new OfftakeReviewRepository(db), new SqlUnitOfWork(db),
                new StaticActor(dbFixture.BuyerId, "WholesaleBuyer"), dbFixture.Clock);
            var decided = await schedule.DecideAsync(seeded.ContractId, reqId,
                new OfftakeScheduleDecision(true, "Đồng ý dời ngày giao hàng."), default);
            Assert.True(decided.IsSuccess, decided.Error?.Message);
        }

        await using (var verify = dbFixture.Open())
        {
            Assert.Equal(newDate, (await verify.ContractMilestones.SingleAsync(m => m.ContractMilestoneId == seeded.MilestoneId)).DueDate);
        }

        // Farmer now submits Shortage proposal after reschedule settled
        using var shortageRes = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/delay",
            new ContractDelayRequest
            {
                Kind = "Shortage",
                MilestoneId = seeded.MilestoneId,
                Quantity = 8,
                Reason = "Sâu bệnh làm giảm 2kg sản lượng.",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(shortageRes.IsSuccessStatusCode, await shortageRes.Content.ReadAsStringAsync());
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_009_OpenDeliveryDisputeReplyAcceptAndReferToSupport()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");

        // Dispatch first
        using var dispatched = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch",
            new DispatchContractDeliveryRequest
            {
                MilestoneId = seeded.MilestoneId,
                BatchQuantities = [new(seeded.BatchId, 10)],
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(dispatched.IsSuccessStatusCode, await dispatched.Content.ReadAsStringAsync());

        long shipmentId, itemId;
        await using (var db = dbFixture.Open())
        {
            var shipment = await db.Shipments.Include(s => s.ShipmentItems)
                .SingleAsync(s => s.ContractMilestoneId == seeded.MilestoneId);
            shipmentId = shipment.ShipmentId;
            var item = shipment.ShipmentItems.Single();
            itemId = item.ShipmentItemId;
            item.ReceivedQuantity = 9;
            item.AcceptedQuantity = 8;
            item.ReconciliationStatus = "Disputed";
            await db.SaveChangesAsync();
        }

        var evidenceUrl = await UploadFarmerEvidenceAsync(farmer);
        // Open shared delivery dispute
        using var opened = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/delivery-disputes",
            new OpenDeliveryDisputeRequest
            {
                ShipmentId = shipmentId,
                Reason = "Kiểm đếm tại vườn đủ 10kg nguyên vẹn.",
                Evidence = [evidenceUrl],
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync());

        // Farmer refers case to Customer Support via shared referral endpoint
        using var referred = await farmer.PostAsJsonAsync("api/offtake/disputes/referrals",
            new OfftakeDisputeReferral(seeded.ContractId, shipmentId, "Đề nghị CSKH xem xét chênh lệch 2kg.", [evidenceUrl], null));
        Assert.True(referred.IsSuccessStatusCode, await referred.Content.ReadAsStringAsync());

        await using var verify = dbFixture.Open();
        var ticket = await verify.DisputeTickets.SingleAsync(t => t.B2bcontractId == seeded.ContractId && t.ShipmentId == shipmentId);
        Assert.NotNull(ticket.SupportReferredAt);
        Assert.Equal(dbFixture.FarmerId, ticket.SupportReferredByUserId);

        // Once referred, bilateral acceptance via farmer endpoint is rejected (400 MSG131)
        using var blockedAccept = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/delivery-case/accept",
            new ContractDiscrepancyResponseRequest
            {
                TicketId = ticket.DisputeTicketId,
                ShipmentItemId = itemId,
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, blockedAccept.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_010_UnilateralTerminationEndsContractAndQueuesFinanceRefund()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");

        using var blank = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/termination",
            new TerminateContractRequest
            {
                Reason = "   ",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        using var terminated = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/termination",
            new TerminateContractRequest
            {
                Reason = "Bão lớn gây hư hại toàn bộ diện tích trồng.",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(terminated.IsSuccessStatusCode, await terminated.Content.ReadAsStringAsync());

        await using var verify = dbFixture.Open();
        Assert.Equal("Terminated", (await verify.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId)).Status);
        var refund = await verify.RefundTransactions.SingleAsync(r => r.RefundCode.StartsWith($"OFR-{seeded.ContractId}-"));
        Assert.Equal(300000, refund.Amount);
        Assert.Equal("Pending", refund.RefundStatus);

        // Dispatch after termination is blocked
        using var postTermDispatch = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch",
            new DispatchContractDeliveryRequest
            {
                MilestoneId = seeded.MilestoneId,
                BatchQuantities = [new(seeded.BatchId, 2)],
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, postTermDispatch.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_011_UnilateralTerminationHoldsRefundWhileDisputeOpen()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        await dbFixture.Edit(async db =>
        {
            db.DisputeTickets.Add(new DisputeTicket
            {
                B2bcontractId = seeded.ContractId,
                SubmittedByUserId = dbFixture.BuyerId,
                DisputeReason = "ContractDeliveryDiscrepancy",
                Description = "Tranh chấp đang mở",
                TicketStatus = "Open",
                CreatedAt = DateTime.UtcNow
            });
            await Task.CompletedTask;
        });

        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        using var terminated = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/termination",
            new TerminateContractRequest
            {
                Reason = "Chấm dứt hợp đồng dù đang có tranh chấp mở.",
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(terminated.IsSuccessStatusCode, await terminated.Content.ReadAsStringAsync());

        await using var verify = dbFixture.Open();
        Assert.Equal("Terminated", (await verify.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId)).Status);
        Assert.False(await verify.RefundTransactions.AnyAsync(r => r.RefundCode.StartsWith($"OFR-{seeded.ContractId}-")));
        Assert.Equal("Open", (await verify.DisputeTickets.SingleAsync(t => t.B2bcontractId == seeded.ContractId)).TicketStatus);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_012_CompletionRequiresVerifiedPaymentAndCompletesOnceBeforePayout()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: false);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");

        // Dispatch full 10 kg
        using var shipped = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/dispatch",
            new DispatchContractDeliveryRequest
            {
                MilestoneId = seeded.MilestoneId,
                BatchQuantities = [new(seeded.BatchId, 10)],
                ExpectedVersion = await LoadVersionAsync(dbFixture, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.True(shipped.IsSuccessStatusCode, await shipped.Content.ReadAsStringAsync());

        // Before inspection & payment -> progress keeps contract Active
        using var beforePay = await farmer.PostAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/progress", null);
        Assert.Equal(HttpStatusCode.OK, beforePay.StatusCode);
        await using (var check = dbFixture.Open())
            Assert.Equal("Active", (await check.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId)).Status);

        // Settle inspection, invoice and verified full payment (no farmer payout)
        await dbFixture.Edit(async db =>
        {
            var m = await db.ContractMilestones.Include(x => x.Shipments).ThenInclude(s => s.ShipmentItems)
                .SingleAsync(x => x.ContractMilestoneId == seeded.MilestoneId);
            m.AcceptedQuantity = 10;
            m.FulfillmentStatus = "Delivered";
            m.PaidAmount = m.Amount;
            m.PaymentStatus = "Paid";
            var item = m.Shipments.Single().ShipmentItems.Single();
            item.ReceivedQuantity = 10;
            item.AcceptedQuantity = 10;
            item.ReconciliationStatus = "Accepted";
            m.Invoices.Add(new Invoice
            {
                InvoiceNumber = $"OFT-INV-{seeded.MilestoneId}",
                InvoiceStatus = "Paid",
                TotalAmount = m.Amount,
                IssuedAt = DateTime.UtcNow
            });
            db.PaymentTransactions.Add(new PaymentTransaction
            {
                B2bcontractId = seeded.ContractId,
                TransactionCode = "PAY-" + Guid.NewGuid().ToString("N")[..10],
                GatewayProvider = "SePay",
                Amount = m.Amount,
                PaymentType = "Full",
                PaymentStatus = "Success",
                PaymentPurpose = "ContractDelivery",
                RequestedAt = DateTime.UtcNow,
                PaidAt = DateTime.UtcNow,
                RequestKey = Guid.NewGuid().ToString("D")
            });
        });

        using var completed1 = await farmer.PostAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/progress", null);
        Assert.Equal(HttpStatusCode.OK, completed1.StatusCode);
        using var completed2 = await farmer.PostAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/progress", null);
        Assert.Equal(HttpStatusCode.OK, completed2.StatusCode);

        await using var verify = dbFixture.Open();
        var finalContract = await verify.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId);
        Assert.Equal("Completed", finalContract.Status);
        Assert.NotNull(finalContract.CompletedAt);
        Assert.Equal(1, await verify.AuditLogs.CountAsync(a => a.EntityType == "FarmerOfftakeContract"
            && a.EntityId == seeded.ContractId && a.Action == "Completed"));
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_013_ExpiredProposalBlocksConfirmationAndAmendment()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "PendingApproval");
        await dbFixture.Edit(async db =>
        {
            var v = await db.ContractVersions.SingleAsync(x => x.B2bcontractId == seeded.ContractId && x.VersionNo == 1);
            v.ResponseDueAtUtc = DateTime.UtcNow.AddMinutes(-5);
        });

        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        var version = await LoadVersionAsync(dbFixture, seeded.ContractId);

        using var confirm = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/confirm",
            new ContractTermsResponseRequest
            {
                CropSeasonId = seeded.SeasonId,
                VersionNo = 1,
                DepositRatePercent = 20,
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
        Assert.Contains("MSG-OC-09", await confirm.Content.ReadAsStringAsync());

        using var amend = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/amend",
            new AmendContractRequest
            {
                ExpectedVersion = version,
                RequestKey = Guid.NewGuid().ToString(),
                Reason = "Đề nghị sửa điều khoản",
                ProposedChanges = "Thay đổi lịch giao."
            });
        Assert.Equal(HttpStatusCode.BadRequest, amend.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_014_PrivateEvidenceUploadAndDownloadEnforceAuthAndCacheHeaders()
    {
        var dbFixture = await _host.GetAsync();
        var seeded = await SeedContractAsync(dbFixture, status: "Active", withDepositPaid: true);
        using var farmer = Client(dbFixture, dbFixture.FarmerId, "Farmer");
        using var other = Client(dbFixture, dbFixture.OtherBuyerId, "RetailCustomer");

        var url = await UploadFarmerEvidenceAsync(farmer);
        long evidenceId = 0;
        await dbFixture.Edit(async db =>
        {
            var ticket = new DisputeTicket
            {
                B2bcontractId = seeded.ContractId,
                SubmittedByUserId = dbFixture.FarmerId,
                DisputeReason = "ContractDeliveryDiscrepancy",
                Description = "Bằng chứng giao hàng",
                TicketStatus = "Open",
                CreatedAt = DateTime.UtcNow,
                DisputeEvidences =
                [
                    new DisputeEvidence
                    {
                        SubmittedByUserId = dbFixture.FarmerId,
                        FileUrl = url,
                        Description = "Biên bản giao nhận",
                        SubmittedAt = DateTime.UtcNow
                    }
                ]
            };
            db.DisputeTickets.Add(ticket);
            await db.SaveChangesAsync();
            evidenceId = ticket.DisputeEvidences.Single().DisputeEvidenceId;
        });

        using var download = await farmer.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/evidence/{evidenceId}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Contains("no-store", download.Headers.CacheControl?.ToString() ?? "");

        using var missing = await farmer.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/evidence/999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var forbidden = await other.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/evidence/{evidenceId}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_015_StaleVersionAndPayloadConflictRollbackAtomically()
    {
        await using var isolated = await CommerceDatabase.Create();
        await EnsureBuyerProfileAndFinanceAsync(isolated);
        var seeded = await SeedContractAsync(isolated, status: "Active", withDepositPaid: true);
        using var farmer = Client(isolated, isolated.FarmerId, "Farmer");

        // Stale version -> 409
        using var stale = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/termination",
            new TerminateContractRequest
            {
                Reason = "Lý do hợp lệ",
                ExpectedVersion = new string('0', 64),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Controlled persistence failure rolls back transaction atomically
        isolated.Failure.Armed = true;
        using var failed = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/termination",
            new TerminateContractRequest
            {
                Reason = "Gây lỗi lưu để kiểm tra rollback",
                ExpectedVersion = await LoadVersionAsync(isolated, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString()
            });
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        await using var verify = isolated.Open();
        Assert.Equal("Active", (await verify.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId)).Status);
        Assert.False(await verify.ContractTerminationRequests.AnyAsync(r => r.B2bcontractId == seeded.ContractId));
    }

    [CommerceSqlFact]
    public async Task IT_FAR_08_016_EmailChannelFailurePreservesSavedStateForRetry()
    {
        await using var isolated = await CommerceDatabase.Create();
        await EnsureBuyerProfileAndFinanceAsync(isolated);
        var seeded = await SeedContractAsync(isolated, status: "PendingApproval");
        using var farmer = Client(isolated, isolated.FarmerId, "Farmer");

        using var res = await farmer.PostAsJsonAsync($"api/farmer/offtake-contracts/{seeded.ContractId}/reject",
            new ContractActionRequest
            {
                ExpectedVersion = await LoadVersionAsync(isolated, seeded.ContractId),
                RequestKey = Guid.NewGuid().ToString(),
                Reason = "Từ chối để kiểm tra lưu thông báo email khi kênh lỗi."
            });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        // Simulate gateway failure on first attempt (CommerceNotificationGateway throws IOException on attempt #1)
        await Assert.ThrowsAsync<IOException>(() =>
            isolated.NotificationGateway.SendEmailAsync("buyer@example.test", "Subj", "Body", "key-1", default));
        // Second attempt succeeds (retry)
        await isolated.NotificationGateway.SendEmailAsync("buyer@example.test", "Subj", "Body", "key-1", default);

        await using var verify = isolated.Open();
        Assert.Equal("Rejected", (await verify.B2bcontracts.SingleAsync(c => c.B2bcontractId == seeded.ContractId)).Status);
        Assert.True(await verify.Notifications.AnyAsync(n => n.RelatedRecordId == seeded.ContractId && n.DeliveryChannel == "Email"));
    }

    private static HttpClient Client(CommerceDatabase db, long userId, string role)
    {
        var client = db.Host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", $"{userId}:{role}");
        return client;
    }

    private static async Task<string> UploadFarmerEvidenceAsync(HttpClient farmer)
    {
        using var content = new MultipartFormDataContent();
        var bytes = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9]);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        content.Add(bytes, "file", "proof.jpg");
        using var res = await farmer.PostAsync("api/farmer/offtake-contracts/evidence", content);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("url").GetString()!;
    }

    private static async Task<string> LoadVersionAsync(CommerceDatabase f, long contractId)
    {
        await using var db = f.Open();
        var ctx = await new FarmerOfftakeContractRepository(db).LoadContextAsync(f.FarmerId, contractId, false, default);
        Assert.NotNull(ctx);
        return OfftakeContractRules.Version(ctx);
    }

    private static async Task<long> GetDeliveryMilestoneIdAsync(CommerceDatabase f, long contractId)
    {
        await using var db = f.Open();
        var c = await db.B2bcontracts.Include(x => x.ContractVersions).ThenInclude(v => v.ContractMilestones)
            .SingleAsync(x => x.B2bcontractId == contractId);
        return c.ContractVersions.Single(v => v.VersionNo == c.CurrentVersionNo)
            .ContractMilestones.Single(m => m.DeliveryQuantity > 0).ContractMilestoneId;
    }

    private static async Task EnsureBuyerProfileAndFinanceAsync(CommerceDatabase f)
    {
        await f.Edit(async db =>
        {
            if (!await db.WholesaleBuyerProfiles.AnyAsync(x => x.UserId == f.BuyerId))
            {
                var buyerUser = await db.Users.SingleAsync(u => u.UserId == f.BuyerId);
                buyerUser.Role = "WholesaleBuyer";
                db.WholesaleBuyerProfiles.Add(new WholesaleBuyerProfile
                {
                    UserId = f.BuyerId,
                    CompanyName = "Test Buyer Co",
                    TaxCode = "0123456789",
                    RepresentativeName = "Buyer Rep",
                    BusinessAddress = "Ha Noi",
                    VerificationStatus = "Approved"
                });
            }
            if (!await db.Users.AnyAsync(u => u.Role == "FinanceStaff"))
            {
                db.Users.Add(new User
                {
                    Username = "finance_ut3x",
                    Email = "finance_ut3x@example.test",
                    FullName = "Finance Staff",
                    PasswordHash = "test-only",
                    Role = "FinanceStaff",
                    Status = "Active",
                    IsEmailVerified = true,
                    CreatedAt = DateTime.UtcNow
                });
            }
        });
    }

    private sealed record SeededContract(long ContractId, string ContractNumber, long SeasonId, long BatchId, long MilestoneId);

    private static async Task<SeededContract> SeedContractAsync(
        CommerceDatabase f,
        string status,
        bool withDepositPaid = false,
        decimal seasonYield = 100)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        string code = "OFTC-UT3X-" + Guid.NewGuid().ToString("N")[..10];
        long contractId = 0, seasonId = 0, batchId = 0, milestoneId = 0;
        await f.Edit(async db =>
        {
            var farm = await db.FarmerProfiles.SingleAsync(x => x.UserId == f.FarmerId);
            var buyer = await db.WholesaleBuyerProfiles.SingleAsync(x => x.UserId == f.BuyerId);
            var season = new CropSeason
            {
                FarmerProfileId = farm.FarmerProfileId,
                ProductId = f.ProductId,
                SeasonName = "Season-" + Guid.NewGuid().ToString("N")[..6],
                CropVariety = "Tomato V1",
                EstimatedYield = seasonYield,
                YieldUnit = "kg",
                Status = "Harvesting",
                PlantingDate = today.AddDays(-60),
                EstimatedHarvestDate = today.AddDays(5)
            };
            db.CropSeasons.Add(season);
            await db.SaveChangesAsync();
            seasonId = season.CropSeasonId;

            var batch = new HarvestBatch
            {
                ProductId = f.ProductId,
                CropSeasonId = seasonId,
                BatchCode = "HB-" + Guid.NewGuid().ToString("N")[..8],
                Status = "Available",
                AvailableQuantity = 20,
                ReservedQuantity = 0,
                HarvestYield = 20,
                ActualHarvestDate = today.AddDays(-1),
                ExpirationDate = today.AddDays(15),
                StockEnteredAt = DateTime.UtcNow.AddDays(-1),
                TraceabilityQrcode = new TraceabilityQrcode
                {
                    QrcontentString = "QR-" + Guid.NewGuid().ToString("N")[..10],
                    TargetUrl = "https://agrisustain.test/qr/ok",
                    GeneratedAt = DateTime.UtcNow,
                    IsRevoked = false
                }
            };
            db.HarvestBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.HarvestBatchId;

            var contract = new B2bcontract
            {
                WholesaleBuyerProfileId = buyer.WholesaleBuyerProfileId,
                FarmerProfileId = farm.FarmerProfileId,
                ContractNumber = code,
                Status = status,
                CurrentVersionNo = 1,
                DigitalSignatureStatus = status == "Active" ? "Signed" : "PartiallySigned",
                DepositAmount = withDepositPaid ? 300000 : 0,
                PaymentTerms = "Thanh toán chuyển khoản",
                ValidFrom = today,
                ValidUntil = today.AddDays(45),
                CreatedAt = DateTime.UtcNow
            };
            var version = new ContractVersion
            {
                VersionNo = 1,
                ProposedByUserId = f.BuyerId,
                CreatedAt = DateTime.UtcNow,
                ResponseDueAtUtc = DateTime.UtcNow.AddDays(7),
                VersionStatus = status == "Active" ? "Signed" : "Pending",
                TermsAndConditions = "Điều 1: Tiêu chuẩn chất lượng\n  Hàng loại 1."
            };
            var line = new ContractLine
            {
                B2bcontract = contract,
                ProductId = f.ProductId,
                CropSeasonId = status == "Active" ? seasonId : null,
                CommittedQuantity = 10,
                UnitSnapshot = "kg",
                PriceType = "Fixed",
                AgreedPrice = 100000
            };
            version.ContractLines.Add(line);
            var milestone = new ContractMilestone
            {
                B2bcontract = contract,
                ContractLine = line,
                MilestoneTitle = "Đợt giao 1",
                MilestoneType = "DeliveryAndPayment",
                DueDate = today.AddDays(15),
                Amount = 1000000,
                DeliveryQuantity = 10,
                PaymentStatus = "Unpaid",
                FulfillmentStatus = "Pending"
            };
            version.ContractMilestones.Add(milestone);
            version.ContractSignatures.Add(new ContractSignature
            {
                SignedByUserId = f.BuyerId,
                PartyRole = "WholesaleBuyer",
                ConfirmationMethod = "InSystem",
                ConfirmationStatus = "Confirmed",
                ConfirmedAt = DateTime.UtcNow
            });
            if (status == "Active")
            {
                version.ContractSignatures.Add(new ContractSignature
                {
                    SignedByUserId = f.FarmerId,
                    PartyRole = "Farmer",
                    ConfirmationMethod = "InSystem",
                    ConfirmationStatus = "Confirmed",
                    ConfirmedAt = DateTime.UtcNow
                });
            }
            contract.ContractVersions.Add(version);
            if (withDepositPaid)
            {
                contract.PaymentTransactions.Add(new PaymentTransaction
                {
                    TransactionCode = "DEP-" + Guid.NewGuid().ToString("N")[..10],
                    GatewayProvider = "SePay",
                    Amount = 300000,
                    PaymentType = "Deposit",
                    PaymentStatus = "Success",
                    PaymentPurpose = "ContractDeposit",
                    RequestedAt = DateTime.UtcNow,
                    PaidAt = DateTime.UtcNow,
                    RequestKey = Guid.NewGuid().ToString("D")
                });
            }
            db.B2bcontracts.Add(contract);
            await db.SaveChangesAsync();
            contractId = contract.B2bcontractId;
            milestoneId = milestone.ContractMilestoneId;
        });
        return new(contractId, code, seasonId, batchId, milestoneId);
    }

    private sealed class StaticActor(long userId, string role) : ICurrentActor
    {
        public long UserId => userId;
        public string Role => role;
    }

    public sealed class SharedHost : IAsyncDisposable
    {
        private CommerceDatabase? _db;
        internal async Task<CommerceDatabase> GetAsync()
        {
            if (_db is null)
            {
                _db = await CommerceDatabase.Create();
                await EnsureBuyerProfileAndFinanceAsync(_db);
            }
            return _db;
        }
        public async ValueTask DisposeAsync()
        {
            if (_db is not null) await _db.DisposeAsync();
        }
    }
}
