using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

[Trait("UseCase", "UC-CS-02")]
public sealed class OfftakeDeliveryDisputeIntegrationTests : IClassFixture<OfftakeDeliveryDisputeIntegrationTests.SharedHost>
{
    private readonly SharedHost _host;

    public OfftakeDeliveryDisputeIntegrationTests(SharedHost host) => _host = host;

    [CommerceSqlFact]
    public async Task IT_CS_02_001_ListFilterSearchAndPaginationEndToEnd()
    {
        var h = await _host.GetAsync();
        var unreferred = await SeedDisputeAsync(h, referred: false);
        var pending = await SeedDisputeAsync(h, referred: true, ticketStatus: "Open");
        var underReview = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id);
        var waiting = await SeedDisputeAsync(h, referred: true, ticketStatus: "WaitingCustomerInfo", assignedTo: h.Support1Id, withOpenEvidenceReq: true);
        var resolved = await SeedDisputeAsync(h, referred: true, ticketStatus: "Resolved", assignedTo: h.Support1Id);

        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        // Unreferred excluded
        var rUnref = await GetDataAsync(support, $"api/support/offtake-delivery-disputes?keyword=DSP-{unreferred.TicketId}");
        Assert.Equal(0, rUnref.GetProperty("total").GetInt32());

        // Search by DSP code, SH code, and contract number + status filters
        Assert.Equal(1, (await GetDataAsync(support, $"api/support/offtake-delivery-disputes?keyword=DSP-{pending.TicketId}&status=PendingReview")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await GetDataAsync(support, $"api/support/offtake-delivery-disputes?keyword=SH-{underReview.ShipmentId}&status=UnderReview")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await GetDataAsync(support, $"api/support/offtake-delivery-disputes?keyword={waiting.ContractNumber}&status=WaitingEvidence")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await GetDataAsync(support, $"api/support/offtake-delivery-disputes?keyword={resolved.ContractNumber}&status=Resolved")).GetProperty("total").GetInt32());

        // Empty filter match returns total = 0 and empty rows
        var empty = await GetDataAsync(support, "api/support/offtake-delivery-disputes?keyword=NONEXISTENT-DSP-999");
        Assert.Equal(0, empty.GetProperty("total").GetInt32());
        Assert.Equal(0, empty.GetProperty("rows").GetArrayLength());
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_002_ListRejectsUnauthorizedAndInvalidFilters()
    {
        var h = await _host.GetAsync();
        using var anon = h.Db.Host.GetTestClient();
        using var farmer = Client(h.Db, h.Db.FarmerId, "Farmer");
        using var buyer = Client(h.Db, h.Db.BuyerId, "WholesaleBuyer");
        using var inactive = Client(h.Db, h.InactiveSupportId, "CustomerSupport");
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("api/support/offtake-delivery-disputes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.GetAsync("api/support/offtake-delivery-disputes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.GetAsync("api/support/offtake-delivery-disputes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inactive.GetAsync("api/support/offtake-delivery-disputes")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync($"api/support/offtake-delivery-disputes?keyword={new string('a', 101)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync("api/support/offtake-delivery-disputes?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync("api/support/offtake-delivery-disputes?page=1000001")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync("api/support/offtake-delivery-disputes?status=InvalidStatus")).StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_003_DetailDisplaysCaseLotsConversationAndBlocksUnreferred()
    {
        var h = await _host.GetAsync();
        var referred = await SeedDisputeAsync(h, referred: true, ticketStatus: "Open");
        var unreferred = await SeedDisputeAsync(h, referred: false, ticketStatus: "Open");
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        var detail = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{referred.TicketId}");
        Assert.Equal(referred.ContractNumber, detail.GetProperty("contractNumber").GetString());
        Assert.Equal("PendingReview", detail.GetProperty("status").GetString());
        Assert.True(detail.GetProperty("canTake").GetBoolean());
        Assert.Equal(64, detail.GetProperty("version").GetString()!.Length);
        var lot = Assert.Single(detail.GetProperty("lots").EnumerateArray());
        Assert.Equal(10m, lot.GetProperty("shipped").GetDecimal());
        Assert.Equal(9m, lot.GetProperty("received").GetDecimal());
        Assert.Equal(7m, lot.GetProperty("accepted").GetDecimal());

        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync($"api/support/offtake-delivery-disputes/{unreferred.TicketId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync("api/support/offtake-delivery-disputes/999999")).StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_004_TakeCaseAssignsReviewerIsIdempotentAndBlocksSecondStaff()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "Open");
        using var support1 = Client(h.Db, h.Support1Id, "CustomerSupport");
        using var support2 = Client(h.Db, h.Support2Id, "CustomerSupport");

        Assert.Equal(HttpStatusCode.OK, (await support1.PostAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/take", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support1.PostAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/take", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support2.PostAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/take", null)).StatusCode);

        await using var verify = h.Db.Open();
        var ticket = await verify.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId);
        Assert.Equal("UnderReview", ticket.TicketStatus);
        Assert.Equal(h.Support1Id, ticket.AssignedStaffUserId);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_005_RequestEvidenceNotifiesRequestedPartyAndBlocksDuplicates()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 60);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        var url = $"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence-requests";

        // Invalid party / blank / overlong note -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryEvidenceRequest("Invalid", "Gửi ảnh", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryEvidenceRequest("Farmer", "   ", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryEvidenceRequest("Farmer", new string('n', 501), null))).StatusCode);

        // Valid request to Both -> 200, 2 requests + 4 notices
        using var ok = await support.PostAsJsonAsync(url, new OfftakeDeliveryEvidenceRequest("Both", "Gửi ảnh cân hàng và phiếu xuất kho.", null));
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());

        // Duplicate open request -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync(url, new OfftakeDeliveryEvidenceRequest("Farmer", "Yêu cầu trùng.", null))).StatusCode);

        await using var verify = h.Db.Open();
        Assert.Equal(2, await verify.DisputeEvidenceRequests.CountAsync(r => r.DisputeTicketId == seeded.TicketId && r.RequestStatus == "Pending"));
        Assert.Equal(4, await verify.Notifications.CountAsync(n => n.RelatedRecordId == seeded.ContractId && n.Content.Contains($"DSP-{seeded.TicketId}")));
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_006_PartySupplementsRequestedEvidenceReopensReviewAndNotifiesSupport()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 60);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        using var farmer = Client(h.Db, h.Db.FarmerId, "Farmer");

        using var reqRes = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence-requests",
            new OfftakeDeliveryEvidenceRequest("Farmer", "Gửi ảnh cân tại vườn.", null));
        Assert.True(reqRes.IsSuccessStatusCode, await reqRes.Content.ReadAsStringAsync());

        long reqId;
        await using (var db = h.Db.Open())
            reqId = (await db.DisputeEvidenceRequests.SingleAsync(r => r.DisputeTicketId == seeded.TicketId)).EvidenceRequestId;

        var fileUrl = await UploadEvidenceAsync(farmer, "api/farmer/offtake-contracts/evidence");

        // Missing file for open request -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await farmer.PostAsJsonAsync($"api/offtake/disputes/{seeded.TicketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Nộp thiếu file", []) { RequestId = reqId })).StatusCode);

        // Wrong RequestId -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await farmer.PostAsJsonAsync($"api/offtake/disputes/{seeded.TicketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Sai mã yêu cầu", [fileUrl]) { RequestId = reqId + 999 })).StatusCode);

        // Valid supplement answers request, transitions back to UnderReview, notifies Support
        using var supplied = await farmer.PostAsJsonAsync($"api/offtake/disputes/{seeded.TicketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Đính kèm ảnh cân hàng.", [fileUrl]) { RequestId = reqId });
        Assert.True(supplied.IsSuccessStatusCode, await supplied.Content.ReadAsStringAsync());

        var detail = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.Equal("UnderReview", detail.GetProperty("status").GetString());
        await using var verify = h.Db.Open();
        Assert.NotNull((await verify.DisputeEvidenceRequests.SingleAsync(r => r.EvidenceRequestId == reqId)).RespondedAt);
        Assert.True(await verify.Notifications.AnyAsync(n => n.UserId == h.Support1Id && n.RelatedRecordId == seeded.ContractId));
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_007_DecisionBlockedDuringInitialOrEvidenceWaitWindowThenAllowedAfterExpiry()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 1);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        var detail1 = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.False(detail1.GetProperty("canDecide").GetBoolean());
        var v1 = detail1.GetProperty("version").GetString();

        // Both decision and defer blocked while initial 48h window is open
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Quyết định sớm.", v1, [new(seeded.ItemId, 10m, 9m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/review-note",
            new OfftakeDeliveryReviewNote("Ghi chú sớm.", v1))).StatusCode);

        // Expire the 48h initial response window + add an overdue evidence request
        await h.Db.Edit(async db =>
        {
            var t = await db.DisputeTickets.SingleAsync(x => x.DisputeTicketId == seeded.TicketId);
            t.SupportReferredAt = h.Db.Clock.GetUtcNow().UtcDateTime.AddHours(-50);
            db.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
            {
                DisputeTicketId = seeded.TicketId, RequestedPartyUserId = h.Db.FarmerId,
                RequestedByUserId = h.Support1Id, RequestStatus = DisputeTicket.EvidenceRequestPending,
                Instructions = "Hết hạn", RequestedAt = h.Db.Clock.GetUtcNow().UtcDateTime.AddHours(-49),
                DueAt = h.Db.Clock.GetUtcNow().UtcDateTime.AddHours(-1)
            });
        });

        var detail2 = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.True(detail2.GetProperty("canDecide").GetBoolean());
        var v2 = detail2.GetProperty("version").GetString();

        using var decided = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Đã hết hạn phản hồi, xử theo bằng chứng hiện có.", v2, [new(seeded.ItemId, 9m, 9m)]));
        Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        await using var verify = h.Db.Open();
        Assert.Equal(DisputeTicket.EvidenceRequestExpired,
            (await verify.DisputeEvidenceRequests.SingleAsync(r => r.DisputeTicketId == seeded.TicketId)).RequestStatus);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_008_DeferReviewNotePersistsAuditWithoutChangingQuantities()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();
        var url = $"api/support/offtake-delivery-disputes/{seeded.TicketId}/review-note";

        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryReviewNote("   ", version))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryReviewNote(new string('r', 501), version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync(url, new OfftakeDeliveryReviewNote("Sai version", new string('0', 64)))).StatusCode);

        const string reason = "Cần đối chiếu thêm biên bản vận chuyển trước khi chốt.";
        using var deferred = await support.PostAsJsonAsync(url, new OfftakeDeliveryReviewNote(reason, version));
        Assert.True(deferred.IsSuccessStatusCode, await deferred.Content.ReadAsStringAsync());

        var after = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.Equal("UnderReview", after.GetProperty("status").GetString());
        Assert.Equal(reason, after.GetProperty("reviewNote").GetProperty("reason").GetString());

        await using var verify = h.Db.Open();
        var item = await verify.ShipmentItems.SingleAsync(i => i.ShipmentItemId == seeded.ItemId);
        Assert.Equal(9m, item.ReceivedQuantity);
        Assert.Equal(7m, item.AcceptedQuantity);
        Assert.Equal("Disputed", item.ReconciliationStatus);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_009_DecideInFavorOfFarmerReconcilesLotsFinalizesMilestoneAndNotifiesBothParties()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        using var farmer = Client(h.Db, h.Db.FarmerId, "Farmer");

        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();
        using var decided = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Bằng chứng cân tại vườn xác nhận đủ 10 kg đạt chuẩn.", version, [new(seeded.ItemId, 10m, 10m)]));
        Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        // Support view shows Resolved with finding and 0 remaining
        var supportView = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.Equal("Resolved", supportView.GetProperty("status").GetString());
        Assert.Equal("Farmer", supportView.GetProperty("result").GetProperty("finding").GetString());
        Assert.Equal(0m, supportView.GetProperty("result").GetProperty("remaining").GetDecimal());

        // Farmer view sees identical decision
        using var farmerRes = await farmer.GetAsync($"api/farmer/offtake-contracts/{seeded.ContractId}");
        Assert.Equal(HttpStatusCode.OK, farmerRes.StatusCode);
        Assert.Contains("Farmer", await farmerRes.Content.ReadAsStringAsync());

        // Database verified: lots, shipment, milestone, invoice, audit, and 4 notifications (MSG-CS-10)
        await using var verify = h.Db.Open();
        var item = await verify.ShipmentItems.Include(i => i.Shipment).SingleAsync(i => i.ShipmentItemId == seeded.ItemId);
        Assert.Equal(10m, item.AcceptedQuantity);
        Assert.Equal("Resolved", item.ReconciliationStatus);
        Assert.Equal("Received", item.Shipment.ShipmentStatus);
        Assert.True(await verify.Invoices.AnyAsync(inv => inv.ContractMilestoneId == seeded.MilestoneId && inv.InvoiceNumber.StartsWith("OFT-INV-")));
        Assert.Equal(4, await verify.Notifications.CountAsync(n => n.RelatedRecordId == seeded.ContractId && n.Content.Contains($"DSP-{seeded.TicketId}")));
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_010_DecideInFavorOfWholesaleBuyerAndBlocksPostResolutionEdits()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        using var farmer = Client(h.Db, h.Db.FarmerId, "Farmer");

        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();
        using var decided = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("WholesaleBuyer", "Xác nhận chỉ có 7 kg đạt chuẩn, còn thiếu 3 kg.", version, [new(seeded.ItemId, 9m, 7m)]));
        Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        var after = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.Equal("WholesaleBuyer", after.GetProperty("result").GetProperty("finding").GetString());
        Assert.Equal(3m, after.GetProperty("result").GetProperty("remaining").GetDecimal());
        Assert.False(after.GetProperty("canDecide").GetBoolean());

        // Decided case is strictly read-only across all endpoints
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/take", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence-requests",
            new OfftakeDeliveryEvidenceRequest("Farmer", "Thêm bằng chứng", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/review-note",
            new OfftakeDeliveryReviewNote("Ghi chú lại", after.GetProperty("version").GetString()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Đổi kết quả", after.GetProperty("version").GetString(), [new(seeded.ItemId, 10m, 10m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await farmer.PostAsJsonAsync($"api/offtake/disputes/{seeded.TicketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Phản hồi sau khi đóng.", []))).StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_011_DecideRejectsInvalidFindingReasonAndLotQuantities()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();
        var url = $"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision";

        // Invalid finding / reason (MSG-CS-08)
        using var r1 = await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Partial", "Hợp lệ", version, [new(seeded.ItemId, 9m, 8m)]));
        Assert.True(r1.StatusCode == HttpStatusCode.BadRequest, $"{r1.StatusCode}: {await r1.Content.ReadAsStringAsync()} | {h.Db.Errors}");
        using var r2 = await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "   ", version, [new(seeded.ItemId, 9m, 8m)]));
        Assert.True(r2.StatusCode == HttpStatusCode.BadRequest, $"{r2.StatusCode}: {await r2.Content.ReadAsStringAsync()} | {h.Db.Errors}");
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", new string('a', 501), version, [new(seeded.ItemId, 9m, 8m)]))).StatusCode);

        // Invalid lot quantities (MSG-CS-09)
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "Hợp lệ", version, [new(seeded.ItemId, 9m, -1m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "Hợp lệ", version, [new(seeded.ItemId, 7m, 8m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "Hợp lệ", version, [new(seeded.ItemId, 11m, 9m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "Hợp lệ", version, [new(seeded.ItemId, 9.1234m, 8m)]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync(url, new OfftakeDeliveryDecision("Farmer", "Hợp lệ", version, []))).StatusCode);

        await using var verify = h.Db.Open();
        Assert.Equal("UnderReview", (await verify.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId)).TicketStatus);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_012_DecideBlocksAlreadyInvoicedLotsAndStaleVersion()
    {
        var h = await _host.GetAsync();
        var invoiced = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55, withInvoicedLot: true);
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        var vInvoiced = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{invoiced.TicketId}")).GetProperty("version").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{invoiced.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Lô đã lập hóa đơn.", vInvoiced, [new(invoiced.ItemId, 9m, 8m)]))).StatusCode);

        var staleCase = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id, referredHoursAgo: 55);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{staleCase.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Version cũ.", new string('0', 64), [new(staleCase.ItemId, 9m, 8m)]))).StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_013_DecideOnTerminatedContractResolvesDisputeAndReleasesDepositSettlement()
    {
        var h = await _host.GetAsync();
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "UnderReview", assignedTo: h.Support1Id,
            referredHoursAgo: 55, contractStatus: "Terminated");
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");

        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();
        using var decided = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("WholesaleBuyer", "Xác định 6 kg nghiệm thu trên hợp đồng đã chấm dứt.", version, [new(seeded.ItemId, 8m, 6m)]));
        Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());

        var after = await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}");
        Assert.Equal("Resolved", after.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("result").GetProperty("remaining").ValueKind);

        await using var verify = h.Db.Open();
        Assert.Equal("Resolved", (await verify.ShipmentItems.SingleAsync(i => i.ShipmentItemId == seeded.ItemId)).ReconciliationStatus);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_014_PrivateEvidenceDownloadChecksSupportRoleAndHeaders()
    {
        var h = await _host.GetAsync();
        using var farmer = Client(h.Db, h.Db.FarmerId, "Farmer");
        using var support = Client(h.Db, h.Support1Id, "CustomerSupport");
        var fileUrl = await UploadEvidenceAsync(farmer, "api/farmer/offtake-contracts/evidence");
        var seeded = await SeedDisputeAsync(h, referred: true, ticketStatus: "Open", evidenceUrl: fileUrl, evidenceOwner: h.Db.FarmerId);
        var unreferred = await SeedDisputeAsync(h, referred: false, ticketStatus: "Open", evidenceUrl: fileUrl, evidenceOwner: h.Db.FarmerId);

        using var ok = await support.GetAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence/{seeded.EvidenceId}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("no-store", ok.Headers.CacheControl?.ToString() ?? "");

        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence/999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync($"api/support/offtake-delivery-disputes/{unreferred.TicketId}/evidence/{unreferred.EvidenceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.GetAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/evidence/{seeded.EvidenceId}")).StatusCode);
    }

    [CommerceSqlFact]
    public async Task IT_CS_02_015_PersistenceFailureRollsBackAndNoticeFailureKeepsDecision()
    {
        await using var isolated = await CommerceDatabase.Create();
        var env = await PrepareUsersAsync(isolated);
        var seeded = await SeedDisputeAsync(env, referred: true, ticketStatus: "UnderReview", assignedTo: env.Support1Id, referredHoursAgo: 55);
        using var support = Client(isolated, env.Support1Id, "CustomerSupport");

        var version = (await GetDataAsync(support, $"api/support/offtake-delivery-disputes/{seeded.TicketId}")).GetProperty("version").GetString();

        // 1. Save failure rolls back decision atomically
        isolated.Failure.Armed = true;
        using var failed = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Kiểm tra rollback khi lỗi DB.", version, [new(seeded.ItemId, 10m, 10m)]));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        await using (var check = isolated.Open())
            Assert.Equal("UnderReview", (await check.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId)).TicketStatus);

        // 2. Normal decision commits and email channel failure still preserves saved decision for retry
        using var ok = await support.PostAsJsonAsync($"api/support/offtake-delivery-disputes/{seeded.TicketId}/decision",
            new OfftakeDeliveryDecision("Farmer", "Quyết định hợp lệ sau khi khôi phục.", version, [new(seeded.ItemId, 10m, 10m)]));
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());

        await Assert.ThrowsAsync<IOException>(() =>
            isolated.NotificationGateway.SendEmailAsync("farmer@example.test", "MSG-CS-10", "Decision", "dsp-1", default));
        await isolated.NotificationGateway.SendEmailAsync("farmer@example.test", "MSG-CS-10", "Decision", "dsp-1", default);

        await using var verify = isolated.Open();
        Assert.Equal("Resolved", (await verify.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId)).TicketStatus);
        Assert.Equal(2, await verify.Notifications.CountAsync(n => n.RelatedRecordId == seeded.ContractId && n.DeliveryChannel == "Email"));
    }

    private static HttpClient Client(CommerceDatabase db, long userId, string role)
    {
        var client = db.Host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", $"{userId}:{role}");
        return client;
    }

    private static async Task<JsonElement> GetDataAsync(HttpClient client, string url)
    {
        using var res = await client.GetAsync(url);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement.Clone();
        return root.TryGetProperty("data", out var data) ? data : root;
    }

    private static async Task<string> UploadEvidenceAsync(HttpClient client, string url)
    {
        using var content = new MultipartFormDataContent();
        var bytes = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9]);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        content.Add(bytes, "file", "evidence.jpg");
        using var res = await client.PostAsync(url, content);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("url").GetString()!;
    }

    internal sealed record Env(CommerceDatabase Db, long Support1Id, long Support2Id, long InactiveSupportId);
    private sealed record SeededDispute(long ContractId, string ContractNumber, long MilestoneId, long ShipmentId, long ItemId, long TicketId, long EvidenceId);

    private static async Task<Env> PrepareUsersAsync(CommerceDatabase dbFixture)
    {
        long s1 = 0, s2 = 0, sOff = 0;
        await dbFixture.Edit(async db =>
        {
            s1 = await db.Users.Where(u => u.Role == "CustomerSupport" && u.Status == "Active")
                .Select(u => u.UserId).FirstAsync();
            var u2 = new User
            {
                Username = "support2_" + Guid.NewGuid().ToString("N")[..6],
                Email = "support2@cs02.test", FullName = "Support Two",
                PasswordHash = "test-only", Role = "CustomerSupport", Status = "Active",
                IsEmailVerified = true, CreatedAt = dbFixture.Clock.GetUtcNow().UtcDateTime
            };
            var uOff = new User
            {
                Username = "supportoff_" + Guid.NewGuid().ToString("N")[..6],
                Email = "supportoff@cs02.test", FullName = "Support Inactive",
                PasswordHash = "test-only", Role = "CustomerSupport", Status = "Inactive",
                IsEmailVerified = true, CreatedAt = dbFixture.Clock.GetUtcNow().UtcDateTime
            };
            db.Users.AddRange(u2, uOff);
            if (!await db.WholesaleBuyerProfiles.AnyAsync(w => w.UserId == dbFixture.BuyerId))
            {
                var buyer = await db.Users.SingleAsync(u => u.UserId == dbFixture.BuyerId);
                buyer.Role = "WholesaleBuyer";
                db.WholesaleBuyerProfiles.Add(new WholesaleBuyerProfile
                {
                    UserId = dbFixture.BuyerId, CompanyName = "Wholesale CS02 Co",
                    TaxCode = "0102030405", RepresentativeName = "Buyer CS02",
                    BusinessAddress = "Ha Noi", VerificationStatus = "Approved"
                });
            }
            await db.SaveChangesAsync();
            s2 = u2.UserId; sOff = uOff.UserId;
        });
        return new(dbFixture, s1, s2, sOff);
    }

    private static async Task<SeededDispute> SeedDisputeAsync(
        Env env,
        bool referred,
        string ticketStatus = "Open",
        long? assignedTo = null,
        int referredHoursAgo = 2,
        string contractStatus = "Active",
        bool withOpenEvidenceReq = false,
        bool withInvoicedLot = false,
        string? evidenceUrl = null,
        long? evidenceOwner = null)
    {
        var now = env.Db.Clock.GetUtcNow().UtcDateTime;
        var code = "OFTC-CS02-" + Guid.NewGuid().ToString("N")[..10];
        long contractId = 0, milestoneId = 0, shipmentId = 0, itemId = 0, ticketId = 0, evidenceId = 0;

        await env.Db.Edit(async db =>
        {
            var farm = await db.FarmerProfiles.SingleAsync(x => x.UserId == env.Db.FarmerId);
            var wb = await db.WholesaleBuyerProfiles.SingleAsync(x => x.UserId == env.Db.BuyerId);
            var season = await db.CropSeasons.FirstAsync(s => s.ProductId == env.Db.ProductId);

            var contract = new B2bcontract
            {
                WholesaleBuyerProfileId = wb.WholesaleBuyerProfileId, FarmerProfileId = farm.FarmerProfileId,
                ContractNumber = code, Status = contractStatus, CurrentVersionNo = 1,
                DigitalSignatureStatus = "Signed", DepositAmount = 100000,
                ValidFrom = new(2026, 10, 20), ValidUntil = new(2026, 12, 20), CreatedAt = now.AddDays(-5)
            };
            var version = new ContractVersion
            {
                VersionNo = 1, ProposedByUserId = env.Db.BuyerId, CreatedAt = now.AddDays(-5),
                VersionStatus = "Signed", TermsAndConditions = "Điều 1: Cam kết chất lượng"
            };
            var line = new ContractLine
            {
                B2bcontract = contract, ProductId = env.Db.ProductId, CropSeasonId = season.CropSeasonId,
                CommittedQuantity = 10, UnitSnapshot = "kg", PriceType = "Fixed", AgreedPrice = 25000
            };
            version.ContractLines.Add(line);
            var milestone = new ContractMilestone
            {
                B2bcontract = contract, ContractLine = line, MilestoneTitle = "Đợt giao 1",
                MilestoneType = "DeliveryAndPayment", DueDate = new(2026, 11, 15),
                Amount = 250000, DeliveryQuantity = 10, DeliveredQuantity = 10,
                PaymentStatus = "Unpaid", FulfillmentStatus = "Shipped"
            };
            version.ContractMilestones.Add(milestone);
            contract.ContractVersions.Add(version);

            var order = new Order
            {
                BuyerUserId = env.Db.BuyerId, OrderCode = "ORD-" + Guid.NewGuid().ToString("N")[..10],
                OrderType = "Wholesale", OrderDate = now.AddDays(-2), ShippingAddress = "Ha Noi",
                RecipientNameSnapshot = "Buyer CS02", RecipientPhoneSnapshot = "0900000001",
                OrderStatus = "Shipping", TotalAmount = 250000, FinalAmount = 250000,
                CheckoutRequestKey = "ct:" + Guid.NewGuid().ToString("N"),
                PaymentMethod = "Contract", DeliveryMethod = "Contract"
            };
            var seller = new SellerOrder
            {
                Order = order, B2bcontract = contract, FarmerProfileId = farm.FarmerProfileId,
                SellerOrderCode = "SO-" + Guid.NewGuid().ToString("N")[..10],
                Subtotal = 250000, FinalAmount = 250000, Status = "Shipping"
            };
            var orderItem = new OrderItem
            {
                ProductId = env.Db.ProductId, ContractLine = line, ProductNameSnapshot = "Tomato",
                Quantity = 10, UnitSnapshot = "kg", UnitPriceSnapshot = 25000, SubTotal = 250000
            };
            var alloc = new OrderItemBatchAllocation
            {
                OrderItem = orderItem, HarvestBatchId = env.Db.BatchId, AllocatedQuantity = 10,
                AllocationSequence = 1, AllocationStatus = "Shipped", ReservedAt = now.AddDays(-2)
            };
            orderItem.OrderItemBatchAllocations.Add(alloc);
            seller.OrderItems.Add(orderItem);
            var shipment = new Shipment
            {
                SellerOrder = seller, ContractMilestone = milestone,
                ShipmentStatus = "InTransit", ShippedAt = now.AddDays(-2)
            };
            var shipItem = new ShipmentItem
            {
                OrderItemBatchAllocation = alloc, ShippedQuantity = 10,
                ReceivedQuantity = 9, AcceptedQuantity = 7, ReconciliationStatus = "Disputed"
            };
            shipment.ShipmentItems.Add(shipItem);
            seller.Shipments.Add(shipment);
            contract.SellerOrders.Add(seller);
            db.B2bcontracts.Add(contract);
            await db.SaveChangesAsync();

            if (withInvoicedLot)
            {
                var inv = new Invoice
                {
                    ContractMilestoneId = milestone.ContractMilestoneId,
                    InvoiceNumber = "OFT-INV-" + Guid.NewGuid().ToString("N")[..8],
                    InvoiceStatus = "Issued", TotalAmount = 175000, IssuedAt = now.AddDays(-1)
                };
                inv.InvoiceLines.Add(new InvoiceLine
                {
                    ShipmentItemId = shipItem.ShipmentItemId,
                    Quantity = 7, UnitPriceSnapshot = 25000, LineAmount = 175000
                });
                db.Invoices.Add(inv);
                await db.SaveChangesAsync();
            }

            var evidence = new DisputeEvidence
            {
                SubmittedByUserId = evidenceOwner ?? env.Db.BuyerId,
                FileUrl = evidenceUrl ?? $"/private-files/{env.Db.FarmerId}/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.pdf",
                Description = "Bằng chứng kiểm nhận lô hàng", SubmittedAt = now.AddHours(-referredHoursAgo)
            };
            var ticket = new DisputeTicket
            {
                B2bcontractId = contract.B2bcontractId,
                SellerOrderId = seller.SellerOrderId,
                ShipmentId = shipment.ShipmentId,
                SubmittedByUserId = env.Db.BuyerId,
                AssignedStaffUserId = assignedTo,
                DisputeReason = OfftakeDisputeRepository.Reason,
                Description = "Phát hiện 3 kg hư hỏng khi kiểm nhận.",
                TicketStatus = ticketStatus,
                CreatedAt = now.AddHours(-referredHoursAgo - 1),
                SupportReferredAt = referred ? now.AddHours(-referredHoursAgo) : null,
                SupportReferredByUserId = referred ? env.Db.BuyerId : null,
                DisputeEvidences = [evidence]
            };
            if (withOpenEvidenceReq)
            {
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestedPartyUserId = env.Db.FarmerId, RequestedByUserId = env.Support1Id,
                    RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = "Gửi ảnh cân hàng.", RequestedAt = now.AddHours(-1), DueAt = now.AddHours(47)
                });
            }
            db.DisputeTickets.Add(ticket);
            await db.SaveChangesAsync();

            contractId = contract.B2bcontractId;
            milestoneId = milestone.ContractMilestoneId;
            shipmentId = shipment.ShipmentId;
            itemId = shipItem.ShipmentItemId;
            ticketId = ticket.DisputeTicketId;
            evidenceId = evidence.DisputeEvidenceId;
        });

        return new(contractId, code, milestoneId, shipmentId, itemId, ticketId, evidenceId);
    }

    public sealed class SharedHost : IAsyncDisposable
    {
        private Env? _env;
        internal async Task<Env> GetAsync()
        {
            if (_env is null)
            {
                var db = await CommerceDatabase.Create();
                _env = await PrepareUsersAsync(db);
            }
            return _env;
        }
        public async ValueTask DisposeAsync()
        {
            if (_env is not null) await _env.Db.DisposeAsync();
        }
    }
}
