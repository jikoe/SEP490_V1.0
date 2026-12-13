using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.Infrastructure.UnitOfWork;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.UnitTests.UT3X;

[Trait("UseCase", "UC-CS-02")]
public sealed class OfftakeDeliveryDisputeSupportTests : IClassFixture<OfftakeDeliveryDisputeSupportTests.DisputeSupportStore>
{
    private readonly DisputeSupportStore _store;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public OfftakeDeliveryDisputeSupportTests(DisputeSupportStore store) => _store = store;

    [Fact]
    public async Task UT_CS_02_001_ListDisputesRejectsUnauthorizedActor()
    {
        foreach (var (userId, role) in new[]
        {
            (_store.FarmerUserId, "Farmer"),
            (_store.BuyerUserId, "WholesaleBuyer"),
            (_store.InactiveSupportId, "CustomerSupport")
        })
        {
            await using var db = _store.Open();
            var svc = _store.SupportService(db, userId, role);
            var res = await svc.ListAsync(new OfftakeDeliveryDisputeQuery(), default);
            Assert.Equal("FORBIDDEN", res.Error?.Code);
        }
    }

    [Theory]
    [InlineData("overlong-keyword", "INVALID")]
    [InlineData("page-zero", "INVALID")]
    [InlineData("page-too-high", "INVALID")]
    [InlineData("invalid-status", "INVALID")]
    [InlineData("max-keyword-100", null)]
    [InlineData("max-page-clamped", null)]
    public async Task UT_CS_02_002_ListDisputesValidatesFilterBoundariesAndPageClamping(string scenario, string? expectedError)
    {
        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var query = scenario switch
        {
            "overlong-keyword" => new OfftakeDeliveryDisputeQuery(Keyword: new string('k', 101)),
            "page-zero" => new OfftakeDeliveryDisputeQuery(Page: 0),
            "page-too-high" => new OfftakeDeliveryDisputeQuery(Page: 1_000_001),
            "invalid-status" => new OfftakeDeliveryDisputeQuery(Status: "Open"),
            "max-keyword-100" => new OfftakeDeliveryDisputeQuery(Keyword: new string('z', 100), Status: "PendingReview", Page: 1),
            _ => new OfftakeDeliveryDisputeQuery(Page: 1_000_000)
        };

        var res = await svc.ListAsync(query, default);

        if (expectedError is not null)
        {
            Assert.Equal(expectedError, res.Error?.Code);
        }
        else
        {
            Assert.True(res.IsSuccess, res.Error?.Message);
            var json = Json(res.Value);
            Assert.True(json.GetProperty("page").GetInt32() >= 1);
            Assert.Equal(10, json.GetProperty("pageSize").GetInt32());
        }
    }

    [Fact]
    public async Task UT_CS_02_003_ListDisputesFiltersByStatusAndSearchesCodes()
    {
        var unreferred = await _store.SeedDisputeAsync(referred: false);
        var pending = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open");
        var underReview = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview", assignedTo: _store.Support1Id);
        var waiting = await _store.SeedDisputeAsync(referred: true, ticketStatus: "WaitingCustomerInfo", assignedTo: _store.Support1Id, withOpenEvidenceReq: true);
        var resolved = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Resolved", assignedTo: _store.Support1Id);

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");

        // Unreferred ticket never appears in Support queue
        var searchUnreferred = Json((await svc.ListAsync(new($"DSP-{unreferred.TicketId}"), default)).Value);
        Assert.Equal(0, searchUnreferred.GetProperty("total").GetInt32());

        // Search by DSP-id, SH-id, and ContractNumber
        Assert.Equal(1, Json((await svc.ListAsync(new($"DSP-{pending.TicketId}", "PendingReview"), default)).Value).GetProperty("total").GetInt32());
        Assert.Equal(1, Json((await svc.ListAsync(new($"SH-{underReview.ShipmentId}", "UnderReview"), default)).Value).GetProperty("total").GetInt32());
        Assert.Equal(1, Json((await svc.ListAsync(new(waiting.ContractNumber, "WaitingEvidence"), default)).Value).GetProperty("total").GetInt32());
        Assert.Equal(1, Json((await svc.ListAsync(new(resolved.ContractNumber, "Resolved"), default)).Value).GetProperty("total").GetInt32());

        // Empty filter match returns total = 0 and empty rows
        var noMatch = Json((await svc.ListAsync(new("NO-SUCH-CONTRACT-XYZ"), default)).Value);
        Assert.Equal(0, noMatch.GetProperty("total").GetInt32());
        Assert.Equal(0, noMatch.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task UT_CS_02_004_DetailReturnsCaseLotsConversationAndActionFlags()
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open");
        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");

        var res = await svc.DetailAsync(seeded.TicketId, default);
        Assert.True(res.IsSuccess, res.Error?.Message);
        var detail = Json(res.Value);
        Assert.Equal(seeded.TicketId, detail.GetProperty("id").GetInt64());
        Assert.Equal(seeded.ContractNumber, detail.GetProperty("contractNumber").GetString());
        Assert.Equal(seeded.ShipmentId, detail.GetProperty("shipmentId").GetInt64());
        Assert.Equal("PendingReview", detail.GetProperty("status").GetString());
        Assert.True(detail.GetProperty("canTake").GetBoolean());
        Assert.False(detail.GetProperty("canRequest").GetBoolean());
        Assert.False(detail.GetProperty("canDecide").GetBoolean());
        Assert.Equal(64, detail.GetProperty("version").GetString()!.Length);
        var lot = Assert.Single(detail.GetProperty("lots").EnumerateArray());
        Assert.Equal(seeded.ItemId, lot.GetProperty("itemId").GetInt64());
        Assert.Equal(10m, lot.GetProperty("shipped").GetDecimal());
        Assert.Equal(9m, lot.GetProperty("received").GetDecimal());
        Assert.Equal(7m, lot.GetProperty("accepted").GetDecimal());
    }

    [Fact]
    public async Task UT_CS_02_005_DetailRejectsUnauthorizedUnreferredAndMissingShipment()
    {
        var unreferred = await _store.SeedDisputeAsync(referred: false);
        var noShipment = await _store.SeedDisputeAsync(referred: true, clearShipment: true);

        await using var db = _store.Open();
        var farmerSvc = _store.SupportService(db, _store.FarmerUserId, "Farmer");
        Assert.Equal("FORBIDDEN", (await farmerSvc.DetailAsync(noShipment.TicketId, default)).Error?.Code);

        var supportSvc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        Assert.Equal("NOT_FOUND", (await supportSvc.DetailAsync(999999, default)).Error?.Code);
        Assert.Equal("NOT_FOUND", (await supportSvc.DetailAsync(unreferred.TicketId, default)).Error?.Code);
        Assert.Equal("CONFLICT", (await supportSvc.DetailAsync(noShipment.TicketId, default)).Error?.Code);
    }

    [Fact]
    public async Task UT_CS_02_006_TakeCaseTransitionsOpenToUnderReviewAndIsIdempotent()
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open");
        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");

        var first = await svc.TakeAsync(seeded.TicketId, default);
        var repeat = await svc.TakeAsync(seeded.TicketId, default);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(repeat.IsSuccess, repeat.Error?.Message);
        await using var verify = _store.Open();
        var ticket = await verify.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId);
        Assert.Equal("UnderReview", ticket.TicketStatus);
        Assert.Equal(_store.Support1Id, ticket.AssignedStaffUserId);
    }

    [Fact]
    public async Task UT_CS_02_007_TakeCaseRejectsOtherStaffOrAlreadyResolvedCase()
    {
        var taken = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview", assignedTo: _store.Support1Id);
        var resolved = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Resolved", assignedTo: _store.Support1Id);

        await using var db = _store.Open();
        var support2 = _store.SupportService(db, _store.Support2Id, "CustomerSupport");
        Assert.Equal("CONFLICT", (await support2.TakeAsync(taken.TicketId, default)).Error?.Code);

        var support1 = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        Assert.Equal("CONFLICT", (await support1.TakeAsync(resolved.TicketId, default)).Error?.Code);

        var unauthorized = _store.SupportService(db, _store.BuyerUserId, "WholesaleBuyer");
        Assert.Equal("FORBIDDEN", (await unauthorized.TakeAsync(taken.TicketId, default)).Error?.Code);
    }

    [Theory]
    [InlineData("Farmer", 1)]
    [InlineData("WholesaleBuyer", 1)]
    [InlineData("Both", 2)]
    public async Task UT_CS_02_008_RequestEvidenceCreates48hRequestAndNotifiesParties(string party, int expectedRequestCount)
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview", assignedTo: _store.Support1Id);
        var clock = new MutableClock(DisputeSupportStore.T0);
        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);

        var res = await svc.RequestEvidenceAsync(seeded.TicketId,
            new OfftakeDeliveryEvidenceRequest(party, "Vui lòng cung cấp ảnh cân hàng có ngày giờ.", null), default);

        Assert.True(res.IsSuccess, res.Error?.Message);
        await using var verify = _store.Open();
        var ticket = await verify.DisputeTickets.Include(t => t.DisputeEvidenceRequests)
            .SingleAsync(t => t.DisputeTicketId == seeded.TicketId);
        Assert.Equal("WaitingCustomerInfo", ticket.TicketStatus);
        Assert.Equal(expectedRequestCount, ticket.DisputeEvidenceRequests.Count);
        Assert.All(ticket.DisputeEvidenceRequests, r =>
        {
            Assert.Equal("Pending", r.RequestStatus);
            Assert.Equal(DisputeSupportStore.T0.UtcDateTime.AddHours(48), r.DueAt);
        });
        var notices = await verify.Notifications.Where(n => n.RelatedRecordId == seeded.ContractId
            && n.Content.Contains($"DSP-{seeded.TicketId}")).ToListAsync();
        Assert.Equal(expectedRequestCount * 2, notices.Count); // Email + InApp per party
    }

    [Theory]
    [InlineData("Farmer", "   ", false)]
    [InlineData("Farmer", "501", false)]
    [InlineData("Admin", "Gửi ảnh cân", false)]
    [InlineData("", "Gửi ảnh cân", false)]
    [InlineData("Farmer", "1", true)]
    [InlineData("WholesaleBuyer", "500", true)]
    public async Task UT_CS_02_009_RequestEvidenceValidatesNoteBoundariesAndParty(string party, string noteToken, bool shouldSucceed)
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview", assignedTo: _store.Support1Id);
        string note = noteToken switch
        {
            "1" => " X ",
            "500" => new string('e', 500),
            "501" => new string('e', 501),
            _ => noteToken
        };

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var res = await svc.RequestEvidenceAsync(seeded.TicketId, new OfftakeDeliveryEvidenceRequest(party, note, null), default);

        if (shouldSucceed) Assert.True(res.IsSuccess, res.Error?.Message);
        else Assert.Equal("INVALID", res.Error?.Code);
    }

    [Fact]
    public async Task UT_CS_02_010_RequestEvidenceBlocksDuplicateUnassignedOrWrongState()
    {
        var open = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open");
        var assigned = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview", assignedTo: _store.Support1Id);
        var clock = new MutableClock(DisputeSupportStore.T0);

        await using (var db = _store.Open())
        {
            var svc1 = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);
            // Open (not yet taken) -> CONFLICT
            Assert.Equal("CONFLICT", (await svc1.RequestEvidenceAsync(open.TicketId,
                new("Farmer", "Gửi biên bản", null), default)).Error?.Code);

            // Different staff -> CONFLICT
            var svc2 = _store.SupportService(db, _store.Support2Id, "CustomerSupport", clock);
            Assert.Equal("CONFLICT", (await svc2.RequestEvidenceAsync(assigned.TicketId,
                new("Farmer", "Gửi biên bản", null), default)).Error?.Code);

            // First request to Farmer succeeds
            Assert.True((await svc1.RequestEvidenceAsync(assigned.TicketId,
                new("Farmer", "Gửi biên bản lần 1", null), default)).IsSuccess);

            // Duplicate open unexpired request for Farmer (directly or via Both) -> CONFLICT
            Assert.Equal("CONFLICT", (await svc1.RequestEvidenceAsync(assigned.TicketId,
                new("Farmer", "Gửi lại biên bản", null), default)).Error?.Code);
            Assert.Equal("CONFLICT", (await svc1.RequestEvidenceAsync(assigned.TicketId,
                new("Both", "Gửi cả hai bên", null), default)).Error?.Code);

            // After 48h expiry, new request is allowed
            clock.Advance(TimeSpan.FromHours(48).Add(TimeSpan.FromMinutes(1)));
            Assert.True((await svc1.RequestEvidenceAsync(assigned.TicketId,
                new("Farmer", "Yêu cầu bổ sung sau khi hết hạn", null), default)).IsSuccess);
        }
    }

    [Fact]
    public async Task UT_CS_02_011_DeferReviewNoteKeepsUnderReviewWithoutMutatingLots()
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 50);

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var version = Json((await svc.DetailAsync(seeded.TicketId, default)).Value).GetProperty("version").GetString();
        const string note = "Bằng chứng hiện tại chưa đủ căn cứ kết luận, giữ hồ sơ để xác minh thêm.";

        var first = await svc.DeferAsync(seeded.TicketId, new OfftakeDeliveryReviewNote(note, version), default);
        Assert.True(first.IsSuccess, first.Error?.Message);

        // Repeat with identical reason (using refreshed version) is idempotent without duplicate audit
        var detail = Json((await svc.DetailAsync(seeded.TicketId, default)).Value);
        Assert.Equal(note, detail.GetProperty("reviewNote").GetProperty("reason").GetString());
        var v2 = detail.GetProperty("version").GetString();
        var repeat = await svc.DeferAsync(seeded.TicketId, new OfftakeDeliveryReviewNote(note, v2), default);
        Assert.True(repeat.IsSuccess, repeat.Error?.Message);

        await using var verify = _store.Open();
        Assert.Equal("UnderReview", (await verify.DisputeTickets.SingleAsync(t => t.DisputeTicketId == seeded.TicketId)).TicketStatus);
        var item = await verify.ShipmentItems.SingleAsync(i => i.ShipmentItemId == seeded.ItemId);
        Assert.Equal(9m, item.ReceivedQuantity);
        Assert.Equal(7m, item.AcceptedQuantity);
        Assert.Equal("Disputed", item.ReconciliationStatus);
        Assert.Equal(1, await verify.AuditLogs.CountAsync(a => a.EntityId == seeded.TicketId
            && a.Action == "OfftakeDeliveryReviewDeferred"));
    }

    [Theory]
    [InlineData("waiting-initial", "CONFLICT")]
    [InlineData("blank-reason", "INVALID")]
    [InlineData("overlong-reason", "INVALID")]
    [InlineData("stale-version", "CONFLICT")]
    [InlineData("wrong-staff", "CONFLICT")]
    [InlineData("min-1", null)]
    [InlineData("max-500", null)]
    public async Task UT_CS_02_012_DeferReviewNoteValidatesReasonWaitingWindowAndVersion(string scenario, string? expectedError)
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: scenario == "waiting-initial" ? 1 : 50);

        await using var db = _store.Open();
        var actorId = scenario == "wrong-staff" ? _store.Support2Id : _store.Support1Id;
        var svc = _store.SupportService(db, actorId, "CustomerSupport");
        var version = scenario == "stale-version"
            ? new string('0', 64)
            : Json((await _store.SupportService(db, _store.Support1Id, "CustomerSupport").DetailAsync(seeded.TicketId, default)).Value)
                .GetProperty("version").GetString();

        string reason = scenario switch
        {
            "blank-reason" => "   ",
            "overlong-reason" => new string('d', 501),
            "min-1" => " Z ",
            "max-500" => new string('d', 500),
            _ => "Cần xác minh bổ sung từ hai bên."
        };

        var res = await svc.DeferAsync(seeded.TicketId, new OfftakeDeliveryReviewNote(reason, version), default);

        if (expectedError is not null) Assert.Equal(expectedError, res.Error?.Code);
        else Assert.True(res.IsSuccess, res.Error?.Message);
    }

    [Fact]
    public async Task UT_CS_02_013_DecideInFavorOfFarmerUpdatesLotsStatusAuditAndNotices()
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "WaitingCustomerInfo",
            assignedTo: _store.Support1Id, referredHoursAgo: 60, withExpiredEvidenceReq: true);

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var version = Json((await svc.DetailAsync(seeded.TicketId, default)).Value).GetProperty("version").GetString();

        var decision = new OfftakeDeliveryDecision("Farmer", "Biên bản cân tại vườn và vận đơn khớp 9.5 kg đạt chuẩn.",
            version, [new(seeded.ItemId, 9.5m, 9.5m)]);
        var res = await svc.DecideAsync(seeded.TicketId, decision, default);
        Assert.True(res.IsSuccess, res.Error?.Message);

        await using var verify = _store.Open();
        var ticket = await verify.DisputeTickets.Include(t => t.DisputeEvidenceRequests)
            .SingleAsync(t => t.DisputeTicketId == seeded.TicketId);
        Assert.Equal("Resolved", ticket.TicketStatus);
        Assert.Equal("Farmer", ticket.FaultParty);
        Assert.Equal(_store.Support1Id, ticket.AssignedStaffUserId);
        Assert.Equal("Expired", Assert.Single(ticket.DisputeEvidenceRequests).RequestStatus);

        var item = await verify.ShipmentItems.Include(i => i.Shipment).ThenInclude(s => s.SellerOrder).ThenInclude(so => so.Order)
            .SingleAsync(i => i.ShipmentItemId == seeded.ItemId);
        Assert.Equal(9.5m, item.ReceivedQuantity);
        Assert.Equal(9.5m, item.AcceptedQuantity);
        Assert.Equal("Resolved", item.ReconciliationStatus);
        Assert.Equal("Received", item.Shipment.ShipmentStatus);
        Assert.Equal("Received", item.Shipment.SellerOrder.Status);
        Assert.Equal("Received", item.Shipment.SellerOrder.Order.OrderStatus);

        Assert.True(await verify.AuditLogs.AnyAsync(a => a.EntityId == seeded.ContractId
            && a.Action == "OfftakeDeliveryDecision"));
        var notices = await verify.Notifications.Where(n => n.RelatedRecordId == seeded.ContractId
            && n.Content.Contains($"DSP-{seeded.TicketId}")).ToListAsync();
        Assert.Equal(4, notices.Count); // Farmer & Buyer, InApp + Email

        var after = Json((await svc.DetailAsync(seeded.TicketId, default)).Value);
        Assert.Equal("Resolved", after.GetProperty("status").GetString());
        Assert.False(after.GetProperty("canTake").GetBoolean());
        Assert.False(after.GetProperty("canRequest").GetBoolean());
        Assert.False(after.GetProperty("canDecide").GetBoolean());
        Assert.Equal("Farmer", after.GetProperty("result").GetProperty("finding").GetString());
        Assert.Equal(0.5m, after.GetProperty("result").GetProperty("remaining").GetDecimal());
    }

    [Fact]
    public async Task UT_CS_02_014_DecideInFavorOfWholesaleBuyerAndTerminatedContract()
    {
        var active = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 50, contractStatus: "Active");
        var terminated = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 50, contractStatus: "Terminated");

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");

        // Active contract -> WholesaleBuyer wins, remaining quantity shown, post-resolution read-only
        var vActive = Json((await svc.DetailAsync(active.TicketId, default)).Value).GetProperty("version").GetString();
        Assert.True((await svc.DecideAsync(active.TicketId, new("WholesaleBuyer", "Ảnh kiểm nhận chứng minh 3 kg hư hỏng.",
            vActive, [new(active.ItemId, 10m, 7m)]), default)).IsSuccess);
        var activeAfter = Json((await svc.DetailAsync(active.TicketId, default)).Value);
        Assert.Equal(3m, activeAfter.GetProperty("result").GetProperty("remaining").GetDecimal());
        Assert.Equal("CONFLICT", (await svc.DecideAsync(active.TicketId, new("Farmer", "Đổi ý",
            activeAfter.GetProperty("version").GetString(), [new(active.ItemId, 10m, 10m)]), default)).Error?.Code);
        Assert.Equal("CONFLICT", (await svc.RequestEvidenceAsync(active.TicketId, new("Farmer", "Xin thêm", null), default)).Error?.Code);

        // Terminated contract -> still decidable, remaining is null
        var vTerm = Json((await svc.DetailAsync(terminated.TicketId, default)).Value).GetProperty("version").GetString();
        Assert.True((await svc.DecideAsync(terminated.TicketId, new("WholesaleBuyer", "Chốt 6 kg trên hợp đồng đã chấm dứt.",
            vTerm, [new(terminated.ItemId, 8m, 6m)]), default)).IsSuccess);
        var termAfter = Json((await svc.DetailAsync(terminated.TicketId, default)).Value);
        Assert.Equal(JsonValueKind.Null, termAfter.GetProperty("result").GetProperty("remaining").ValueKind);
    }

    [Theory]
    [InlineData("Partial", "Lý do hợp lệ", "INVALID")]
    [InlineData("", "Lý do hợp lệ", "INVALID")]
    [InlineData(null, "Lý do hợp lệ", "INVALID")]
    [InlineData("Farmer", "   ", "INVALID")]
    [InlineData("Farmer", "501", "INVALID")]
    [InlineData("Farmer", "1", null)]
    [InlineData("WholesaleBuyer", "500", null)]
    public async Task UT_CS_02_015_DecideValidatesFindingAndReasonBoundaries(string? finding, string reasonToken, string? expectedError)
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 50);
        string reason = reasonToken switch
        {
            "1" => " R ",
            "500" => new string('q', 500),
            "501" => new string('q', 501),
            _ => reasonToken
        };

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var version = Json((await svc.DetailAsync(seeded.TicketId, default)).Value).GetProperty("version").GetString();

        var res = await svc.DecideAsync(seeded.TicketId,
            new OfftakeDeliveryDecision(finding, reason, version, [new(seeded.ItemId, 9m, 8m)]), default);

        if (expectedError is not null) Assert.Equal(expectedError, res.Error?.Code);
        else Assert.True(res.IsSuccess, res.Error?.Message);
    }

    [Theory]
    [InlineData("negative-accepted", 5, -0.001, "INVALID")]
    [InlineData("accepted-gt-received", 7, 8, "INVALID")]
    [InlineData("received-gt-shipped", 10.001, 9, "INVALID")]
    [InlineData("four-decimals", 9.1234, 8, "INVALID")]
    [InlineData("missing-lot", 0, 0, "INVALID")]
    [InlineData("duplicate-lot", 9, 8, "INVALID")]
    [InlineData("unknown-lot", 9, 8, "INVALID")]
    [InlineData("zero-boundary", 0, 0, null)]
    [InlineData("full-shipped-boundary", 10, 10, null)]
    [InlineData("three-decimals-boundary", 9.875, 8.125, null)]
    public async Task UT_CS_02_016_DecideValidatesPerLotQuantityBoundariesAndIntegrity(
        string scenario, double received, double accepted, string? expectedError)
    {
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 50);

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var version = Json((await svc.DetailAsync(seeded.TicketId, default)).Value).GetProperty("version").GetString();

        IReadOnlyList<OfftakeDeliveryDecisionLot> lots = scenario switch
        {
            "missing-lot" => [],
            "duplicate-lot" => [new(seeded.ItemId, 9m, 8m), new(seeded.ItemId, 9m, 8m)],
            "unknown-lot" => [new(999999, 9m, 8m)],
            _ => [new(seeded.ItemId, (decimal)received, (decimal)accepted)]
        };

        var res = await svc.DecideAsync(seeded.TicketId,
            new OfftakeDeliveryDecision("Farmer", "Kiểm tra biên số lượng lô giao.", version, lots), default);

        if (expectedError is not null) Assert.Equal(expectedError, res.Error?.Code);
        else Assert.True(res.IsSuccess, res.Error?.Message);
    }

    [Fact]
    public async Task UT_CS_02_017_DecideBlockedWhileAwaitingResponseOrEvidence()
    {
        var clock = new MutableClock(DisputeSupportStore.T0);
        // Case 1: Initial 48h window active (referred 2h ago, no party reply)
        var initialWait = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 2);
        // Case 2: Open unexpired evidence request
        var evidenceWait = await _store.SeedDisputeAsync(referred: true, ticketStatus: "WaitingCustomerInfo",
            assignedTo: _store.Support1Id, referredHoursAgo: 60, withOpenEvidenceReq: true);

        await using var db = _store.Open();
        var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);

        var v1 = Json((await svc.DetailAsync(initialWait.TicketId, default)).Value).GetProperty("version").GetString();
        Assert.Equal("CONFLICT", (await svc.DecideAsync(initialWait.TicketId,
            new("Farmer", "Quyết định sớm khi chưa hết 48h.", v1, [new(initialWait.ItemId, 10m, 9m)]), default)).Error?.Code);

        var v2 = Json((await svc.DetailAsync(evidenceWait.TicketId, default)).Value).GetProperty("version").GetString();
        Assert.Equal("CONFLICT", (await svc.DecideAsync(evidenceWait.TicketId,
            new("WholesaleBuyer", "Quyết định khi đang chờ bằng chứng.", v2, [new(evidenceWait.ItemId, 9m, 7m)]), default)).Error?.Code);

        // Advance clock past 48h -> both become decidable
        clock.Advance(TimeSpan.FromHours(49));
        var v1After = Json((await svc.DetailAsync(initialWait.TicketId, default)).Value).GetProperty("version").GetString();
        Assert.True((await svc.DecideAsync(initialWait.TicketId,
            new("Farmer", "Đã hết hạn phản hồi 48h.", v1After, [new(initialWait.ItemId, 10m, 9m)]), default)).IsSuccess);
    }

    [Theory]
    [InlineData("stale-version", "CONFLICT")]
    [InlineData("invoiced-lot", "CONFLICT")]
    [InlineData("cancelled-contract", "CONFLICT")]
    [InlineData("unassigned-staff", "CONFLICT")]
    public async Task UT_CS_02_018_DecideBlockedByStaleVersionInvoicedLotsOrInvalidContractStatus(string scenario, string expectedCode)
    {
        var seeded = await _store.SeedDisputeAsync(
            referred: true,
            ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id,
            referredHoursAgo: 50,
            contractStatus: scenario == "cancelled-contract" ? "Cancelled" : "Active",
            withInvoicedLot: scenario == "invoiced-lot");

        await using var db = _store.Open();
        var actorId = scenario == "unassigned-staff" ? _store.Support2Id : _store.Support1Id;
        var svc = _store.SupportService(db, actorId, "CustomerSupport");
        var version = scenario == "stale-version"
            ? new string('F', 64)
            : Json((await _store.SupportService(db, _store.Support1Id, "CustomerSupport").DetailAsync(seeded.TicketId, default)).Value)
                .GetProperty("version").GetString();

        var res = await svc.DecideAsync(seeded.TicketId,
            new OfftakeDeliveryDecision("Farmer", "Kiểm tra điều kiện xung đột.", version, [new(seeded.ItemId, 9m, 8m)]), default);

        Assert.Equal(expectedCode, res.Error?.Code);
    }

    [Fact]
    public async Task UT_CS_02_019_EvidencePathChecksAuthorityReferralAndExistence()
    {
        var referred = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open");
        var unreferred = await _store.SeedDisputeAsync(referred: false, ticketStatus: "Open");

        await using var db = _store.Open();
        var support = _store.SupportService(db, _store.Support1Id, "CustomerSupport");
        var farmer = _store.SupportService(db, _store.FarmerUserId, "Farmer");

        Assert.Equal($"/resolved/{referred.EvidenceId}.jpg",
            await support.EvidencePathAsync(referred.TicketId, referred.EvidenceId, default));
        Assert.Null(await support.EvidencePathAsync(referred.TicketId, 999999, default));
        Assert.Null(await support.EvidencePathAsync(unreferred.TicketId, unreferred.EvidenceId, default));
        Assert.Null(await farmer.EvidencePathAsync(referred.TicketId, referred.EvidenceId, default));
    }

    [Fact]
    public async Task UT_CS_02_020_DisplayStatusWaitingPartyAndDeadlineTransitions()
    {
        var clock = new MutableClock(DisputeSupportStore.T0);
        // 1. Referred Open within 48h -> PendingReview, waitingForParty = Farmer, canDecide = false
        var pending = await _store.SeedDisputeAsync(referred: true, ticketStatus: "Open", referredHoursAgo: 47);
        await using (var db = _store.Open())
        {
            var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);
            var d1 = Json((await svc.DetailAsync(pending.TicketId, default)).Value);
            Assert.Equal("PendingReview", d1.GetProperty("status").GetString());
            Assert.Equal("Farmer", d1.GetProperty("waitingForParty").GetString());
            Assert.False(d1.GetProperty("canDecide").GetBoolean());

            // Advance 1 hour -> exact 48h boundary clears waitingForParty
            clock.Advance(TimeSpan.FromHours(1));
            var d2 = Json((await svc.DetailAsync(pending.TicketId, default)).Value);
            Assert.Equal(JsonValueKind.Null, d2.GetProperty("waitingForParty").ValueKind);
        }

        // 2. WaitingEvidence for Both parties -> waitingForParty = Both; at exact 48h flips to UnderReview & canDecide = true
        var bothClock = new MutableClock(DisputeSupportStore.T0);
        var assigned = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 60);
        await using (var db = _store.Open())
        {
            var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport", bothClock);
            Assert.True((await svc.RequestEvidenceAsync(assigned.TicketId, new("Both", "Gửi chứng cứ cả hai bên.", null), default)).IsSuccess);

            var waiting = Json((await svc.DetailAsync(assigned.TicketId, default)).Value);
            Assert.Equal("WaitingEvidence", waiting.GetProperty("status").GetString());
            Assert.Equal("Both", waiting.GetProperty("waitingForParty").GetString());
            Assert.False(waiting.GetProperty("canDecide").GetBoolean());

            bothClock.Advance(TimeSpan.FromHours(48));
            var expired = Json((await svc.DetailAsync(assigned.TicketId, default)).Value);
            Assert.Equal("UnderReview", expired.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, expired.GetProperty("waitingForParty").ValueKind);
            Assert.True(expired.GetProperty("canDecide").GetBoolean());
        }
    }

    [Fact]
    public async Task UT_CS_02_021_ConversationEntriesAndRequestStatusMapping()
    {
        var clock = new MutableClock(DisputeSupportStore.T0);
        var seeded = await _store.SeedDisputeAsync(referred: true, ticketStatus: "UnderReview",
            assignedTo: _store.Support1Id, referredHoursAgo: 60);

        await using (var db = _store.Open())
        {
            var now = DisputeSupportStore.T0.UtcDateTime;
            // Add conversation messages + an unrelated ticket's decision audit to verify per-ticket isolation
            db.AuditLogs.AddRange(
                new AuditLog
                {
                    EntityType = "FarmerOfftakeContract", EntityId = seeded.ContractId,
                    PerformedByUserId = _store.FarmerUserId, Action = OfftakeDisputeService.MessageAction,
                    OccurredAt = now.AddHours(-58),
                    NewValue = JsonSerializer.Serialize(new { Input = new DisputeEntryAudit(seeded.TicketId, 0, "Nông dân phản hồi đã giao đủ.", null, []) })
                },
                new AuditLog
                {
                    EntityType = "FarmerOfftakeContract", EntityId = seeded.ContractId,
                    PerformedByUserId = _store.BuyerUserId, Action = "OfftakeDeliveryReferral",
                    OccurredAt = now.AddHours(-57),
                    NewValue = JsonSerializer.Serialize(new { Input = new DisputeEntryAudit(seeded.TicketId, 1, "Chuyển CSKH phân xử.", null, [seeded.EvidenceId]) })
                },
                new AuditLog
                {
                    EntityType = "FarmerOfftakeContract", EntityId = seeded.ContractId,
                    PerformedByUserId = _store.Support1Id, Action = "OfftakeDeliveryDecision",
                    Reason = "Kết luận của DSP khác", OccurredAt = now.AddMinutes(-5),
                    NewValue = JsonSerializer.Serialize(new { Input = new OfftakeDeliveryDecisionAudit(seeded.TicketId + 999, "WholesaleBuyer", []) })
                }
            );
            // Add one answered, one pending, and one expired evidence request
            db.DisputeEvidenceRequests.AddRange(
                new DisputeEvidenceRequest
                {
                    DisputeTicketId = seeded.TicketId, RequestedPartyUserId = _store.FarmerUserId,
                    RequestedByUserId = _store.Support1Id, RequestStatus = "Answered",
                    Instructions = "Yêu cầu đã trả lời", RequestedAt = now.AddHours(-30), DueAt = now.AddHours(18), RespondedAt = now.AddHours(-20)
                },
                new DisputeEvidenceRequest
                {
                    DisputeTicketId = seeded.TicketId, RequestedPartyUserId = _store.BuyerUserId,
                    RequestedByUserId = _store.Support1Id, RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = "Yêu cầu quá hạn", RequestedAt = now.AddHours(-50), DueAt = now.AddHours(-2)
                },
                new DisputeEvidenceRequest
                {
                    DisputeTicketId = seeded.TicketId, RequestedPartyUserId = _store.FarmerUserId,
                    RequestedByUserId = _store.Support1Id, RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = "Yêu cầu đang mở", RequestedAt = now.AddHours(-1), DueAt = now.AddHours(47)
                }
            );
            await db.SaveChangesAsync();
        }

        await using (var db = _store.Open())
        {
            var svc = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);
            var detail = Json((await svc.DetailAsync(seeded.TicketId, default)).Value);
            var kinds = detail.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("kind").GetString()!).ToArray();
            Assert.Equal(["Opening", "Message", "Referral"], kinds);
            Assert.Equal(JsonValueKind.Null, detail.GetProperty("result").ValueKind);

            var reqStatuses = detail.GetProperty("requests").EnumerateArray()
                .Select(r => r.GetProperty("status").GetString()!).ToArray();
            Assert.Equal(["Expired", "Answered", "Pending"], reqStatuses);
        }
    }

    [Fact]
    public async Task UT_CS_02_022_PartyDisputeReferralAndEvidenceSupplementationRules()
    {
        var seeded = await _store.SeedDisputeAsync(referred: false, ticketStatus: "Open");
        var clock = new MutableClock(DisputeSupportStore.T0);

        await using (var db = _store.Open())
        {
            var farmerDispute = _store.PartyDisputeService(db, _store.FarmerUserId, "Farmer", clock);
            // Missing evidence -> INVALID
            Assert.Equal("INVALID", (await farmerDispute.ReferAsync(
                new(seeded.ContractId, seeded.ShipmentId, "Chuyển CSKH", [], []), default)).Error?.Code);

            // Valid referral with Farmer's owned evidence succeeds and is idempotent
            var refReq = new OfftakeDisputeReferral(seeded.ContractId, seeded.ShipmentId,
                "Hai bên không thống nhất được số lượng nghiệm thu.", ["/valid/farmer-proof.jpg"], null);
            var r1 = await farmerDispute.ReferAsync(refReq, default);
            Assert.True(r1.IsSuccess, r1.Error?.Message);
            var r2 = await farmerDispute.ReferAsync(refReq, default);
            Assert.True(r2.IsSuccess, r2.Error?.Message);

            // Support takes case and requests evidence from Farmer
            var support = _store.SupportService(db, _store.Support1Id, "CustomerSupport", clock);
            Assert.True((await support.TakeAsync(seeded.TicketId, default)).IsSuccess);
            Assert.True((await support.RequestEvidenceAsync(seeded.TicketId,
                new("Farmer", "Gửi phiếu cân tại vườn.", null), default)).IsSuccess);
        }

        long reqId;
        await using (var db = _store.Open())
            reqId = (await db.DisputeEvidenceRequests.SingleAsync(r => r.DisputeTicketId == seeded.TicketId)).EvidenceRequestId;

        await using (var db = _store.Open())
        {
            var farmerDispute = _store.PartyDisputeService(db, _store.FarmerUserId, "Farmer", clock);
            var buyerDispute = _store.PartyDisputeService(db, _store.BuyerUserId, "WholesaleBuyer", clock);

            // Wrong party targeting Farmer's request -> CONFLICT
            Assert.Equal("CONFLICT", (await buyerDispute.SubmitPartyEvidenceAsync(seeded.TicketId,
                new("Nộp nhầm yêu cầu", ["/valid/scale.jpg"]) { RequestId = reqId }, default)).Error?.Code);

            // Farmer targeting request without file -> INVALID
            Assert.Equal("INVALID", (await farmerDispute.SubmitPartyEvidenceAsync(seeded.TicketId,
                new("Không kèm file", []) { RequestId = reqId }, default)).Error?.Code);

            // Farmer submits valid file -> answers request and notifies Support (MSG-OC-18)
            var ok = await farmerDispute.SubmitPartyEvidenceAsync(seeded.TicketId,
                new("Đính kèm phiếu cân tại vườn.", ["/valid/scale.jpg"]) { RequestId = reqId }, default);
            Assert.True(ok.IsSuccess, ok.Error?.Message);
        }

        await using var verify = _store.Open();
        var req = await verify.DisputeEvidenceRequests.SingleAsync(r => r.EvidenceRequestId == reqId);
        Assert.NotNull(req.RespondedAt);
        Assert.True(await verify.Notifications.AnyAsync(n => n.UserId == _store.Support1Id
            && n.RelatedRecordId == seeded.ContractId));
    }

    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value, WebJson);

    public sealed class DisputeSupportStore : IAsyncDisposable
    {
        public static readonly DateTimeOffset T0 = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);
        private readonly string _dbName = "AgriSustain_UnitCS02_" + Guid.NewGuid().ToString("N");
        private string _connection = "";
        private bool _created;

        public long FarmerUserId { get; private set; }
        public long BuyerUserId { get; private set; }
        public long Support1Id { get; private set; }
        public long Support2Id { get; private set; }
        public long InactiveSupportId { get; private set; }
        private long _farmerProfileId, _buyerProfileId, _productId, _seasonId, _batchId;

        public DisputeSupportStore()
        {
            var server = Environment.GetEnvironmentVariable("AGRISUSTAIN_TEST_SQL_SERVER") ?? @"(localdb)\MSSQLLocalDB";
            var csb = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = _dbName,
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 10,
                Pooling = false
            };
            _connection = csb.ConnectionString;
            using var db = Open();
            _created = true;
            db.Database.EnsureCreated();

            User MakeUser(string name, string role, string status = "Active") => new()
            {
                Username = name, Email = name + "@cs02.test", FullName = name,
                PasswordHash = "test-only", Role = role, Status = status,
                IsEmailVerified = true, CreatedAt = T0.UtcDateTime
            };
            var farmer = MakeUser("farmer_cs02", "Farmer");
            var buyer = MakeUser("buyer_cs02", "WholesaleBuyer");
            var s1 = MakeUser("support1_cs02", "CustomerSupport");
            var s2 = MakeUser("support2_cs02", "CustomerSupport");
            var sInactive = MakeUser("support_off", "CustomerSupport", "Inactive");
            db.Users.AddRange(farmer, buyer, s1, s2, sInactive);
            db.SaveChanges();
            FarmerUserId = farmer.UserId; BuyerUserId = buyer.UserId;
            Support1Id = s1.UserId; Support2Id = s2.UserId; InactiveSupportId = sInactive.UserId;

            var farm = new FarmerProfile
            {
                UserId = FarmerUserId, FarmName = "Farm CS02", Address = "Son La",
                ProvinceCode = "SL", RepresentativeName = "Farmer CS02", VerificationStatus = "Approved"
            };
            var wb = new WholesaleBuyerProfile
            {
                UserId = BuyerUserId, CompanyName = "Buyer CS02", TaxCode = "0102030405",
                RepresentativeName = "Buyer Rep", BusinessAddress = "Ha Noi", VerificationStatus = "Approved"
            };
            var cat = new Category { CategoryName = "Fruits", IsActive = true };
            db.AddRange(farm, wb, cat);
            db.SaveChanges();
            _farmerProfileId = farm.FarmerProfileId; _buyerProfileId = wb.WholesaleBuyerProfileId;

            var prod = new Product
            {
                FarmerProfileId = _farmerProfileId, CategoryId = cat.CategoryId,
                ProductName = "Plum", Description = "Fresh plum", Unit = "kg",
                BaseRetailPrice = 50000, WholesaleMinQuantity = 5, WholesalePrice = 40000,
                ApprovalStatus = "Approved", IsPublished = true, CreatedAt = T0.UtcDateTime
            };
            db.Products.Add(prod);
            db.SaveChanges();
            _productId = prod.ProductId;

            var season = new CropSeason
            {
                FarmerProfileId = _farmerProfileId, ProductId = _productId,
                SeasonName = "Winter 2026", CropVariety = "Tam Hoa", EstimatedYield = 1000,
                YieldUnit = "kg", Status = "Harvesting",
                PlantingDate = new(2026, 6, 1), EstimatedHarvestDate = new(2026, 12, 1)
            };
            db.CropSeasons.Add(season);
            db.SaveChanges();
            _seasonId = season.CropSeasonId;

            var batch = new HarvestBatch
            {
                ProductId = _productId, CropSeasonId = _seasonId, BatchCode = "HB-CS02-01",
                Status = "Available", AvailableQuantity = 500, HarvestYield = 500,
                ActualHarvestDate = new(2026, 12, 2), ExpirationDate = new(2026, 12, 30),
                StockEnteredAt = T0.UtcDateTime
            };
            db.HarvestBatches.Add(batch);
            db.SaveChanges();
            _batchId = batch.HarvestBatchId;
        }

        public AgriSustainContext Open() =>
            new(new DbContextOptionsBuilder<AgriSustainContext>().UseSqlServer(_connection).Options);

        public OfftakeDeliveryDisputeSupportService SupportService(
            AgriSustainContext db, long userId, string role, TimeProvider? clock = null) =>
            new(new OfftakeDisputeRepository(db), new OfftakeReviewRepository(db), new OfftakeRepository(db),
                new SqlUnitOfWork(db), new TestActor(userId, role), new TestFiles(), clock ?? new MutableClock(T0));

        public OfftakeDisputeService PartyDisputeService(
            AgriSustainContext db, long userId, string role, TimeProvider? clock = null) =>
            new(new OfftakeDisputeRepository(db), new OfftakeRepository(db), new SqlUnitOfWork(db),
                new TestActor(userId, role), new TestFiles(), clock ?? new MutableClock(T0));

        public sealed record SeededDispute(long ContractId, string ContractNumber, long ShipmentId, long ItemId, long TicketId, long EvidenceId);

        public async Task<SeededDispute> SeedDisputeAsync(
            bool referred,
            string ticketStatus = "Open",
            long? assignedTo = null,
            int referredHoursAgo = 2,
            string contractStatus = "Active",
            bool withOpenEvidenceReq = false,
            bool withExpiredEvidenceReq = false,
            bool withInvoicedLot = false,
            bool clearShipment = false)
        {
            await using var db = Open();
            var now = T0.UtcDateTime;
            var code = "OFTC-CS02-" + Guid.NewGuid().ToString("N")[..10];
            var contract = new B2bcontract
            {
                WholesaleBuyerProfileId = _buyerProfileId, FarmerProfileId = _farmerProfileId,
                ContractNumber = code, Status = contractStatus, CurrentVersionNo = 1,
                DigitalSignatureStatus = "Signed", DepositAmount = 100000,
                ValidFrom = new(2026, 12, 1), ValidUntil = new(2026, 12, 31), CreatedAt = now.AddDays(-5)
            };
            var version = new ContractVersion
            {
                VersionNo = 1, ProposedByUserId = BuyerUserId, CreatedAt = now.AddDays(-5),
                VersionStatus = "Signed", TermsAndConditions = "Điều 1: Giao hàng"
            };
            var line = new ContractLine
            {
                B2bcontract = contract, ProductId = _productId, CropSeasonId = _seasonId,
                CommittedQuantity = 10, UnitSnapshot = "kg", PriceType = "Fixed", AgreedPrice = 40000
            };
            version.ContractLines.Add(line);
            var milestone = new ContractMilestone
            {
                B2bcontract = contract, ContractLine = line, MilestoneTitle = "Đợt 1",
                MilestoneType = "DeliveryAndPayment", DueDate = new(2026, 12, 15),
                Amount = 400000, DeliveryQuantity = 10, DeliveredQuantity = 10,
                PaymentStatus = "Unpaid", FulfillmentStatus = "Shipped"
            };
            version.ContractMilestones.Add(milestone);
            contract.ContractVersions.Add(version);

            var order = new Order
            {
                BuyerUserId = BuyerUserId, OrderCode = "ORD-" + Guid.NewGuid().ToString("N")[..10],
                OrderType = "Wholesale", OrderDate = now.AddDays(-2), ShippingAddress = "Ha Noi",
                RecipientNameSnapshot = "Buyer Rep", RecipientPhoneSnapshot = "0900000001",
                OrderStatus = "Shipping", TotalAmount = 400000, FinalAmount = 400000,
                CheckoutRequestKey = "ct:" + Guid.NewGuid().ToString("N"),
                PaymentMethod = "Contract", DeliveryMethod = "Contract"
            };
            var seller = new SellerOrder
            {
                Order = order, B2bcontract = contract, FarmerProfileId = _farmerProfileId,
                SellerOrderCode = "SO-" + Guid.NewGuid().ToString("N")[..10],
                Subtotal = 400000, FinalAmount = 400000, Status = "Shipping"
            };
            var orderItem = new OrderItem
            {
                ProductId = _productId, ContractLine = line, ProductNameSnapshot = "Plum",
                Quantity = 10, UnitSnapshot = "kg", UnitPriceSnapshot = 40000, SubTotal = 400000
            };
            var alloc = new OrderItemBatchAllocation
            {
                OrderItem = orderItem, HarvestBatchId = _batchId, AllocatedQuantity = 10,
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
                    InvoiceStatus = "Issued", TotalAmount = 280000, IssuedAt = now.AddDays(-1)
                };
                inv.InvoiceLines.Add(new InvoiceLine
                {
                    ShipmentItemId = shipItem.ShipmentItemId,
                    Quantity = 7, UnitPriceSnapshot = 40000, LineAmount = 280000
                });
                db.Invoices.Add(inv);
                await db.SaveChangesAsync();
            }

            var evidence = new DisputeEvidence
            {
                SubmittedByUserId = BuyerUserId, FileUrl = "/valid/buyer-proof.jpg",
                Description = "Ảnh kiểm nhận 3 kg hư hỏng", SubmittedAt = now.AddHours(-referredHoursAgo)
            };
            var ticket = new DisputeTicket
            {
                B2bcontractId = contract.B2bcontractId,
                SellerOrderId = clearShipment ? null : seller.SellerOrderId,
                ShipmentId = clearShipment ? null : shipment.ShipmentId,
                SubmittedByUserId = BuyerUserId,
                AssignedStaffUserId = assignedTo,
                DisputeReason = OfftakeDisputeRepository.Reason,
                Description = "Thiếu và hư hỏng 3 kg lúc kiểm nhận.",
                TicketStatus = ticketStatus,
                CreatedAt = now.AddHours(-referredHoursAgo - 1),
                SupportReferredAt = referred ? now.AddHours(-referredHoursAgo) : null,
                SupportReferredByUserId = referred ? BuyerUserId : null,
                DisputeEvidences = [evidence]
            };
            if (withOpenEvidenceReq)
            {
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestedPartyUserId = FarmerUserId, RequestedByUserId = Support1Id,
                    RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = "Gửi ảnh cân hàng.", RequestedAt = now.AddHours(-1), DueAt = now.AddHours(47)
                });
            }
            if (withExpiredEvidenceReq)
            {
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestedPartyUserId = FarmerUserId, RequestedByUserId = Support1Id,
                    RequestStatus = DisputeTicket.EvidenceRequestPending,
                    Instructions = "Gửi ảnh quá hạn.", RequestedAt = now.AddHours(-50), DueAt = now.AddHours(-2)
                });
            }
            db.DisputeTickets.Add(ticket);
            await db.SaveChangesAsync();

            // Bind evidence filename to its actual ID for path resolution assertions
            evidence.FileUrl = $"/valid/{evidence.DisputeEvidenceId}.jpg";
            await db.SaveChangesAsync();

            return new(contract.B2bcontractId, code, shipment.ShipmentId, shipItem.ShipmentItemId,
                ticket.DisputeTicketId, evidence.DisputeEvidenceId);
        }

        public async ValueTask DisposeAsync()
        {
            if (!_created) return;
            await using var db = Open();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class TestActor(long userId, string role) : ICurrentActor
    {
        public long UserId => userId;
        public string Role => role;
    }

    private sealed class TestFiles : IFarmerComplaintFiles
    {
        public Task<string> SaveAsync(long actor, IFormFile file, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsValidOwnedAsync(long actor, string url, CancellationToken ct) =>
            Task.FromResult(url.StartsWith("/valid/", StringComparison.Ordinal));
        public string? Resolve(long actor, string url) =>
            url.StartsWith("/valid/", StringComparison.Ordinal) ? url.Replace("/valid/", "/resolved/") : null;
    }

    private sealed class MutableClock(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _now = current;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
