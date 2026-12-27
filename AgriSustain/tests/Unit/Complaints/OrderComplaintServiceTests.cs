using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.Complaints;
using AgriSustain.Domain.Entities;
using AgriSustain.UnitTests.DuIte1;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgriSustain.UnitTests.Complaints;

/// <summary>UC-RC-06 unit tests of services, validation and domain rules.</summary>
[Trait("UseCase", "UC-RC-06")]
public sealed class OrderComplaintServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
    private readonly FeedbackStore _store = new();

    private OrderFeedbackService Service() => new(_store, _store, _store, _store, _store.Clock,
        NullLogger<OrderFeedbackService>.Instance);

    private FeedbackStore Eligible()
    {
        _store.Deliver(); return _store;
    }
    private static ComplaintSubmission Request(params long[] ids) => new(ids, "Damaged", "  Packaging was damaged.  ");
    private static FeedbackFile Photo(long length = 100) => new("evidence.png", length, Stream.Null);
    private static FeedbackFile Video(long length = 100) => new("unboxing.MP4", length, Stream.Null);
    private static FeedbackFile[] RequiredEvidence() => [Photo(), Video()];

    [Fact(DisplayName = "[UC-RC-06 #036] Save an image and a video as evidence")]
    public async Task ComplainAsync_ImageAndVideo_SavesBothAsEvidence()
    {
        var result = await Service().ComplainAsync(20, 1, Request(11),
            RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        Assert.Collection(Assert.Single(_store.Tickets).DisputeEvidences,
            image => Assert.EndsWith(".png", image.FileUrl),
            video => Assert.EndsWith(".mp4", video.FileUrl));
    }

    [Fact(DisplayName = "[UC-RC-06 #037] Reject two videos before uploading evidence")]
    public async Task ComplainAsync_TwoVideos_RejectsBeforeSaving()
    {
        var result = await Service().ComplainAsync(20, 1, Request(11), [Photo(), Video(), Video()], default);

        Assert.Equal("INVALID_EVIDENCE", result.Error?.Code);
        Assert.Empty(_store.SavedFiles);
    }

    [Fact(DisplayName = "[UC-RC-06 #038] Reject an empty evidence list before saving")]
    public Task ComplainAsync_NoEvidence_RejectsBeforeSaving() => RejectMissingEvidence([]);

    [Fact(DisplayName = "[UC-RC-06 #039] Reject an image without a video before saving")]
    public Task ComplainAsync_NoVideo_RejectsBeforeSaving() => RejectMissingEvidence([Photo()]);

    [Fact(DisplayName = "[UC-RC-06 #040] Reject a video without an image before saving")]
    public Task ComplainAsync_NoImage_RejectsBeforeSaving() => RejectMissingEvidence([Video()]);

    private async Task RejectMissingEvidence(IReadOnlyList<FeedbackFile> files)
    {
        var result = await Service().ComplainAsync(20, 1, Request(11), files, default);

        Assert.Equal("INVALID_EVIDENCE", result.Error?.Code);
        Assert.Empty(_store.SavedFiles);
        Assert.Empty(_store.Tickets);
    }

    // ---------- UC-RC-06: OrderFeedbackService.ComplainAsync ----------

    [Fact(DisplayName = "[UC-RC-06 #001] Create a ticket waiting for the farmer with selected item metadata")]
    public async Task ComplainAsync_SingleProduct_CreatesTicketWaitingForFarmer()
    {
        Eligible();
        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        var ticket = Assert.Single(_store.Tickets);

        Assert.Equal(DisputeTicket.StatusWaitingInfo, ticket.TicketStatus);
        Assert.Equal("Damaged", ticket.DisputeReason);
        Assert.Contains("#11): Product 11", ticket.Description);
        Assert.EndsWith("\n\nPackaging was damaged.", ticket.Description);
        Assert.DoesNotContain("Số lượng", ticket.Description);
        Assert.Equal(1, _store.Commits);
    }

    [Fact(DisplayName = "[UC-RC-06 #002] Create one ticket containing both selected products")]
    public async Task ComplainAsync_SameSeller_GroupsSameSeller()
    {
        Eligible();
        _store.AddItem(12, 1);
        var response = await Service().ComplainAsync(20, 1, Request(12, 11), RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
        var text = Assert.Single(_store.Tickets).Description!;

        Assert.Contains("#11):", text);
        Assert.Contains("#12):", text);
        Assert.True(text.IndexOf("#11", StringComparison.Ordinal) < text.IndexOf("#12", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "[UC-RC-06 #003] Create one ticket per seller with shared evidence and one commit")]
    public async Task ComplainAsync_DifferentSellers_SeparatesSellerTickets()
    {
        Eligible();
        _store.AddItem(12, 2);
        _store.Deliver();
        var result = await Service().ComplainAsync(20, 1, Request(11, 12), RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Ids.Count);
        Assert.Equal(2, _store.Tickets.Count);
        Assert.Equal(2, _store.Saves);
        Assert.Equal(1, _store.Commits);
        Assert.All(_store.Tickets, t => Assert.Equal(_store.SavedFiles,
            t.DisputeEvidences.Select(evidence => evidence.FileUrl)));
        Assert.Empty(_store.DeletedFiles);
    }

    [Fact(DisplayName = "[UC-RC-06 #004] Reject empty selection without saving")]
    public async Task ComplainAsync_EmptySelection_RejectsEmptySelection()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(), RequiredEvidence(), default);

        Assert.Equal("INVALID_COMPLAINT", response.Error!.Code);
        Assert.Equal(0, _store.Saves);
    }

    [Fact(DisplayName = "[UC-RC-06 #005] Reject duplicate selection")]
    public async Task ComplainAsync_DuplicateIds_RejectsDuplicateIds()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11, 11), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #006] Reject access to another buyer's order")]
    public async Task ComplainAsync_WrongBuyer_RejectsAnotherBuyer()
    {
        Eligible();
        var response = await Service().ComplainAsync(21, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", response.Error!.Code);
        Assert.Empty(_store.Tickets);
    }

    [Fact(DisplayName = "[UC-RC-06 #007] Reject entire selection before uploading evidence")]
    public async Task ComplainAsync_UnknownSelectedItem_RejectsEntireSelection()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11, 99), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
        Assert.Empty(_store.Tickets);
        Assert.Empty(_store.SavedFiles);
        Assert.Equal(0, _store.Commits);
    }

    // ---------- UC-RC-06: OrderFeedbackRules.CanComplain ----------

    [Fact(DisplayName = "[UC-RC-06 #008] Accept the inclusive 48-hour deadline")]
    public async Task CanComplain_ExactDeadline_AcceptsDeadline()
    {
        Eligible();
        _store.Item.SellerOrder.DeliveredAt = _store.Clock.Now.UtcDateTime.AddHours(-48);
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #009] Reject expired complaint window")]
    public async Task CanComplain_AfterDeadline_RejectsExpiredWindow()
    {
        Eligible();
        _store.Item.SellerOrder.DeliveredAt = _store.Clock.Now.UtcDateTime.AddHours(-48).AddTicks(-1);
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #010] Reject a future delivery timestamp")]
    public async Task CanComplain_FutureDelivery_RejectsFutureDelivery()
    {
        Eligible();
        _store.Item.SellerOrder.DeliveredAt = _store.Clock.Now.UtcDateTime.AddTicks(1);
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #011] Accept completed order within 48 hours after delivery")]
    public async Task CanComplain_CompletedOrder_AcceptsWithinDeliveryWindow()
    {
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
        Assert.Equal(DisputeTicket.StatusWaitingInfo, Assert.Single(_store.Tickets).TicketStatus);
        Assert.Equal(1, _store.Commits);
    }

    // ---------- UC-RC-06: OrderFeedbackRules.DeliveredAt ----------

    [Fact(DisplayName = "[UC-RC-06 #012] Use delivery history for complaint eligibility")]
    public async Task DeliveredAt_HistoryFallback_UsesDeliveryHistory()
    {
        Eligible();
        _store.Item.SellerOrder.DeliveredAt = null;
        _store.Item.SellerOrder.OrderStatusHistories.Add(new() { NewStatus = "Delivered", OccurredAt = _store.Clock.Now.UtcDateTime.AddHours(-1) });
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
    }

    // ---------- UC-RC-06: OrderFeedbackRules.CanComplain ----------

    [Fact(DisplayName = "[UC-RC-06 #013] Block another active complaint for the same item")]
    public async Task CanComplain_ActiveComplaint_BlocksDuplicateComplaint()
    {
        Eligible();
        _store.Item.SellerOrder.DisputeTickets.Add(new() { TicketStatus = "Open", Description = OrderFeedbackRules.DescribeComplaint([_store.Item], "Damaged") });
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #014] Permit a complaint for an unaffected line")]
    public async Task CanComplain_OtherLineComplaint_AllowsUnaffectedLine()
    {
        Eligible();
        var other = _store.AddItem(12, 1);
        _store.Item.SellerOrder.DisputeTickets.Add(new() { TicketStatus = "Reviewing", Description = OrderFeedbackRules.DescribeComplaint([other], "Text mentions #11 but not metadata") });
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #015] Treat legacy complaint as covering the whole seller order")]
    public async Task CanComplain_LegacyComplaint_BlocksWholeSellerOrder()
    {
        Eligible();
        _store.Item.SellerOrder.DisputeTickets.Add(new() { TicketStatus = "Open", Description = "Legacy text" });
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    // ---------- UC-RC-06: OrderFeedbackService.ComplainAsync ----------

    [Fact(DisplayName = "[UC-RC-06 #016] Accept maximum description length")]
    public async Task ComplainAsync_MaximumDescription_AcceptsMaximumLength()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11) with { Description = new string('a', 500) }, RequiredEvidence(), default);

        Assert.True(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #017] Reject overlong description")]
    public async Task ComplainAsync_OverlongDescription_RejectsOverlongDescription()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11) with { Description = new string('a', 501) }, RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    [Fact(DisplayName = "[UC-RC-06 #018] Reject an unsupported reason")]
    public async Task ComplainAsync_InvalidReason_RejectsUnknownReason()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11) with { Reason = "Unknown" }, RequiredEvidence(), default);

        Assert.False(response.IsSuccess);
    }

    // ---------- UC-RC-06: OrderFeedbackValidator.AreFilesValid ----------

    [Fact(DisplayName = "[UC-RC-06 #019] Accept attachment count and size boundaries")]
    public async Task AreFilesValid_MaximumEvidence_AcceptsAttachmentLimits()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11),
            [.. Enumerable.Repeat(Photo(5 * 1024 * 1024), 4), Video(20 * 1024 * 1024)], default);

        Assert.True(response.IsSuccess);
        Assert.Equal(5, _store.SavedFiles.Count);
    }

    [Fact(DisplayName = "[UC-RC-06 #020] Reject before any upload")]
    public async Task AreFilesValid_TooManyImages_RejectsBeforeUpload()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11),
            [.. Enumerable.Repeat(Photo(), 5), Video()], default);

        Assert.Equal("INVALID_EVIDENCE", response.Error!.Code);
        Assert.Empty(_store.SavedFiles);
    }

    [Fact(DisplayName = "[UC-RC-06 #021] Reject an oversized image")]
    public async Task AreFilesValid_OversizedImage_RejectsOversizedFile()
    {
        Eligible();
        var response = await Service().ComplainAsync(20, 1, Request(11),
            [Photo(5 * 1024 * 1024 + 1), Video()], default);

        Assert.False(response.IsSuccess);
    }

    // ---------- UC-RC-06: OrderFeedbackService.ComplainAsync ----------

    [Fact(DisplayName = "[UC-RC-06 #022] Delete saved evidence and do not commit")]
    public async Task ComplainAsync_UploadFailure_CleansSavedFiles()
    {
        Eligible();
        _store.UploadFailureAt = 2;
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("INVALID_EVIDENCE", response.Error!.Code);
        Assert.Equal(_store.SavedFiles, _store.DeletedFiles);
        Assert.Equal(0, _store.Commits);
    }

    [Fact(DisplayName = "[UC-RC-06 #023] Return save error, clean files and leave transaction uncommitted")]
    public async Task ComplainAsync_SaveFailure_CleansWithoutCommit()
    {
        Eligible();
        _store.SaveError = new IOException("offline");
        var response = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_SAVE_FAILED", response.Error!.Code);
        Assert.Equal(_store.SavedFiles, _store.DeletedFiles);
        Assert.Equal(0, _store.Commits);
        Assert.Equal(1, _store.UncommittedDisposals);
    }

    [Fact(DisplayName = "[UC-RC-06 #024] Propagate cancellation, clean saved files and do not commit")]
    public async Task ComplainAsync_Cancellation_PropagatesAndCleansFiles()
    {
        Eligible();
        _store.SaveError = new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default));

        Assert.Equal(_store.SavedFiles, _store.DeletedFiles);
        Assert.Equal(0, _store.Commits);
    }

    // ---------- UC-RC-06: Completed orders ----------

    [Fact(DisplayName = "[UC-RC-06 #025] Completing an order does not restart the complaint deadline")]
    public async Task ComplainAsync_CompletedAfterDeadline_RejectsExpiredWindow()
    {
        _store.Item.SellerOrder.DeliveredAt = T0.UtcDateTime.AddHours(-48).AddTicks(-1);
        _store.Item.SellerOrder.ReceivedAt = T0.UtcDateTime;

        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
        Assert.Empty(_store.Tickets);
        Assert.Equal(0, _store.Commits);
    }

    [Fact(DisplayName = "[UC-RC-06 #026] A completed order still requires a delivery timestamp")]
    public async Task ComplainAsync_CompletedWithoutDelivery_RejectsMissingTimestamp()
    {
        _store.Item.SellerOrder.DeliveredAt = null;

        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
        Assert.Empty(_store.Tickets);
    }

    [Fact(DisplayName = "[UC-RC-06 #027] Completed orders cannot duplicate an active line complaint")]
    public async Task ComplainAsync_CompletedWithActiveComplaint_RejectsDuplicate()
    {
        _store.Item.SellerOrder.DisputeTickets.Add(new DisputeTicket
        {
            TicketStatus = "Open",
            Description = OrderFeedbackRules.DescribeComplaint([_store.Item], "Damaged")
        });

        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
        Assert.Empty(_store.Tickets);
    }

    [Fact(DisplayName = "[UC-RC-06 #028] Completed orders remain restricted to their buyer")]
    public async Task ComplainAsync_CompletedOwnedByAnotherBuyer_RejectsAccess()
    {
        var result = await Service().ComplainAsync(21, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
        Assert.Empty(_store.Tickets);
    }

    [Fact(DisplayName = "[UC-RC-06 #029] Submit complaints for multiple products in a completed order")]
    public async Task ComplainAsync_CompletedMultipleSellers_CreatesSellerTickets()
    {
        _store.AddItem(12, 2);

        var result = await Service().ComplainAsync(20, 1, Request(11, 12), RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Ids.Count);
        Assert.Equal(2, _store.Tickets.Count);
        Assert.All(_store.Tickets, ticket =>
        {
            Assert.Equal(DisputeTicket.StatusWaitingInfo, ticket.TicketStatus);
            Assert.Null(ticket.AssignedStaffUserId);
            var request = Assert.Single(ticket.DisputeEvidenceRequests);
            Assert.Equal(30 + ticket.SellerOrderId, request.RequestedPartyUserId);
            Assert.Equal(ticket.SubmittedByUserId, request.RequestedByUserId);
            Assert.Equal("Pending", request.RequestStatus);
            Assert.Equal(T0.UtcDateTime.AddHours(48), request.DueAt);
            Assert.Contains($"#{ticket.DisputeTicketId}", request.Instructions);
            var notices = _store.Notifications.Where(n => n.RelatedRecordId == ticket.DisputeTicketId);
            Assert.Collection(notices,
                n => Assert.Equal(("InApp", "Sent", request.RequestedPartyUserId),
                    (n.DeliveryChannel, n.DeliveryStatus, n.UserId)),
                n => Assert.Equal(("Email", "Pending", request.RequestedPartyUserId),
                    (n.DeliveryChannel, n.DeliveryStatus, n.UserId)));
            var audits = _store.Audits.Where(a => a.EntityId == ticket.DisputeTicketId);
            Assert.Equal(["SubmitComplaint", "RequestComplaintInformation"], audits.Select(a => a.Action));
            Assert.All(audits, a => Assert.Null(a.PerformedByUserId));
        });
        Assert.Equal(1, _store.Commits);
    }

    [Fact(DisplayName = "[UC-RC-06 #030] Feedback context enables complaint and review for an eligible completed order")]
    public async Task GetContextAsync_CompletedWithinWindow_ExposesComplaintAction()
    {
        var result = await Service().GetContextAsync(20, 1, default);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value!.Items);
        Assert.True(item.CanComplain);
        Assert.True(item.CanReview);
    }

    [Fact]
    public async Task ComplainAsync_WaitingForFarmer_BlocksDuplicateProductComplaint()
    {
        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);
        Assert.True(result.IsSuccess);
        _store.Item.SellerOrder.DisputeTickets.Add(Assert.Single(_store.Tickets));

        var duplicate = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", duplicate.Error?.Code);
        Assert.Single(_store.Tickets);
    }

    // ---------- Refuse at delivery (GBR-24, committee comment 1) ----------

    private static ComplaintSubmission Refusal(params long[] ids) =>
        new(ids, OrderFeedbackRules.RefusedAtDeliveryReason, "Thùng hàng bị móp, rau dập.");

    [Fact(DisplayName = "[UC-RC-06 #041] Refuse a parcel out for delivery with one photo")]
    public async Task ComplainAsync_RefuseWhileShipping_CreatesComplaintWithoutVideo()
    {
        _store.Ship();

        var result = await Service().ComplainAsync(20, 1, Refusal(11), [Photo()], default);

        Assert.True(result.IsSuccess);
        var ticket = Assert.Single(_store.Tickets);
        Assert.Equal(OrderFeedbackRules.RefusedAtDeliveryReason, ticket.DisputeReason);
        Assert.Equal(DisputeTicket.StatusWaitingInfo, ticket.TicketStatus);
        Assert.Single(ticket.DisputeEvidences);
        // The parcel is not received and nothing is restocked (BR-CS-06): statuses stay as they were.
        Assert.Equal("Shipping", _store.Item.SellerOrder.Status);
        Assert.Equal("Shipping", _store.Order.OrderStatus);
        Assert.Equal(1, _store.Commits);
    }

    [Fact(DisplayName = "[UC-RC-06 #042] Refusal accepts four photos and one optional video")]
    public async Task ComplainAsync_RefuseMaximumEvidence_Accepts()
    {
        _store.Ship();

        var result = await Service().ComplainAsync(20, 1, Refusal(11),
            [Photo(), Photo(), Photo(), Photo(), Video()], default);

        Assert.True(result.IsSuccess);
        Assert.Equal(5, Assert.Single(_store.Tickets).DisputeEvidences.Count);
    }

    [Theory(DisplayName = "[UC-RC-06 #043] Refusal needs 1–4 photos")]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(5, 0)]
    [InlineData(1, 2)]
    public async Task ComplainAsync_RefuseWrongEvidence_RejectsBeforeSaving(int photos, int videos)
    {
        _store.Ship();
        var files = Enumerable.Range(0, photos).Select(_ => Photo())
            .Concat(Enumerable.Range(0, videos).Select(_ => Video())).ToArray();

        var result = await Service().ComplainAsync(20, 1, Refusal(11), files, default);

        Assert.Equal("INVALID_EVIDENCE", result.Error?.Code);
        Assert.Empty(_store.SavedFiles);
        Assert.Empty(_store.Tickets);
    }

    [Theory(DisplayName = "[UC-RC-06 #044] Refusal is only for a parcel out for delivery")]
    [InlineData("Delivered")]
    [InlineData("Completed")]
    [InlineData("ReadyToShip")]
    public async Task ComplainAsync_RefuseNotShipping_Rejects(string status)
    {
        _store.Order.OrderStatus = status;
        _store.Item.SellerOrder.Status = status;

        var result = await Service().ComplainAsync(20, 1, Refusal(11), [Photo()], default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
        Assert.Empty(_store.SavedFiles);
    }

    [Fact(DisplayName = "[UC-RC-06 #045] A line can be refused only once, even after the refusal is rejected")]
    public async Task ComplainAsync_RefuseTwice_Rejects()
    {
        _store.Ship();
        _store.Item.SellerOrder.DisputeTickets.Add(new()
        {
            TicketStatus = DisputeTicket.StatusRejected,
            DisputeReason = OrderFeedbackRules.RefusedAtDeliveryReason,
            Description = OrderFeedbackRules.DescribeComplaint([_store.Item], "first refusal")
        });

        var result = await Service().ComplainAsync(20, 1, Refusal(11), [Photo()], default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-06 #046] An ordinary complaint still waits for delivery")]
    public async Task ComplainAsync_OrdinaryReasonWhileShipping_Rejects()
    {
        _store.Ship();

        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", result.Error?.Code);
    }

    [Fact(DisplayName = "[UC-RC-06 #047] Feedback context offers refusal, not a complaint, while shipping")]
    public async Task GetContextAsync_Shipping_ExposesRefusalOnly()
    {
        _store.Ship();

        var item = Assert.Single((await Service().GetContextAsync(20, 1, default)).Value!.Items);

        Assert.True(item.CanRefuseDelivery);
        Assert.False(item.CanComplain);
        Assert.True(OrderFeedbackRules.HasRefusableItems(_store.Order));
    }

    // ---------- Test doubles ----------

    // ---------- Return policy (requested quantities, configurable windows, new reasons) ----------

    private OrderFeedbackService PolicyService(int requestHours, int farmerHours) => new(
        _store, _store, _store, _store, _store.Clock, NullLogger<OrderFeedbackService>.Instance,
        new ReturnPolicyRules(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Orders:Returns:RequestWindowHours"] = requestHours.ToString(),
                ["Orders:Returns:FarmerResponseHours"] = farmerHours.ToString()
            }).Build()));

    [Fact(DisplayName = "[RET-01] Requested quantity is recorded on the complaint line")]
    public async Task ComplainAsync_RequestedQuantity_RecordedInDescription()
    {
        Eligible();

        var result = await Service().ComplainAsync(20, 1, Request(11) with { Quantities = [1.5m] },
            RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        var ticket = Assert.Single(_store.Tickets);
        Assert.Contains("(dòng hàng #11): Product 11 [yêu cầu hoàn 1.5/2 kg]", ticket.Description);
        Assert.Equal([(11L, 1.5m)], OrderFeedbackRules.RequestedRefundLines(ticket, ticket.SellerOrder!));
    }

    [Fact(DisplayName = "[RET-02] Without quantities the whole delivered quantity is requested")]
    public async Task ComplainAsync_NoQuantities_RequestsWholeQuantity()
    {
        Eligible();

        var result = await Service().ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        Assert.Contains("[yêu cầu hoàn 2/2 kg]", Assert.Single(_store.Tickets).Description);
    }

    [Theory(DisplayName = "[RET-03] Requested quantity above the delivered quantity, zero or a count mismatch is refused")]
    [InlineData(2.001)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.0001)]
    public async Task ComplainAsync_InvalidQuantity_Refused(decimal quantity)
    {
        Eligible();

        var result = await Service().ComplainAsync(20, 1, Request(11) with { Quantities = [quantity] },
            RequiredEvidence(), default);

        Assert.Equal("INVALID_COMPLAINT", result.Error?.Code);
        Assert.Empty(_store.Tickets);
        Assert.Empty(_store.SavedFiles);
    }

    [Fact(DisplayName = "[RET-04] One quantity for two selected lines is refused")]
    public async Task ComplainAsync_QuantityCountMismatch_Refused()
    {
        _store.AddItem(12, 1);
        Eligible();

        var result = await Service().ComplainAsync(20, 1, Request(11, 12) with { Quantities = [1m] },
            RequiredEvidence(), default);

        Assert.Equal("INVALID_COMPLAINT", result.Error?.Code);
        Assert.Empty(_store.Tickets);
    }

    [Theory(DisplayName = "[RET-05] Wrong item and expired produce are accepted reasons")]
    [InlineData("WrongItem")]
    [InlineData("Expired")]
    public async Task ComplainAsync_NewFreshProduceReasons_Accepted(string reason)
    {
        Eligible();

        var result = await Service().ComplainAsync(20, 1, Request(11) with { Reason = reason },
            RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(reason, Assert.Single(_store.Tickets).DisputeReason);
    }

    [Fact(DisplayName = "[RET-06] The farm's response deadline comes from Orders:Returns:FarmerResponseHours")]
    public async Task ComplainAsync_ConfiguredFarmerWindow_SetsDueAt()
    {
        Eligible();

        var result = await PolicyService(48, 24).ComplainAsync(20, 1, Request(11), RequiredEvidence(), default);

        Assert.True(result.IsSuccess);
        var request = Assert.Single(Assert.Single(_store.Tickets).DisputeEvidenceRequests);
        Assert.Equal(T0.UtcDateTime.AddHours(24), request.DueAt);
        Assert.Contains(_store.Notifications, n => n.Content.Contains("chấp nhận hoàn tiền"));
    }

    [Fact(DisplayName = "[RET-07] The request window comes from Orders:Returns:RequestWindowHours")]
    public async Task ComplainAsync_ConfiguredRequestWindow_Enforced()
    {
        Eligible();
        _store.Item.SellerOrder.DeliveredAt = T0.UtcDateTime.AddHours(-25);

        var shortWindow = await PolicyService(24, 48).ComplainAsync(
            20, 1, Request(11), RequiredEvidence(), default);
        var context = await PolicyService(72, 48).GetContextAsync(20, 1, default);

        Assert.Equal("COMPLAINT_NOT_ELIGIBLE", shortWindow.Error?.Code);
        Assert.Contains("24 giờ", shortWindow.Error!.Message);
        Assert.True(Assert.Single(context.Value!.Items).CanComplain);
        Assert.Equal(72, context.Value.ReturnWindowHours);
    }

    [Fact(DisplayName = "[RET-08] Refusal at the door ignores quantities and covers the whole parcel")]
    public async Task ComplainAsync_Refusal_IgnoresQuantities()
    {
        _store.Ship();

        var result = await Service().ComplainAsync(20, 1, Refusal(11) with { Quantities = [1m] },
            [Photo()], default);

        Assert.True(result.IsSuccess);
        Assert.Contains("[yêu cầu hoàn 2/2 kg]", Assert.Single(_store.Tickets).Description);
    }

    private sealed class FeedbackStore : IOrderFeedbackRepository, IOrderFeedbackStorage,
        IUseCaseUnitOfWork, IPersistenceErrorClassifier
    {
        public FakeClock Clock { get; } = new(T0);
        public Order Order { get; } = new()
        {
            OrderId = 1,
            OrderCode = "UT-ORDER-1",
            BuyerUserId = 20,
            OrderStatus = "Completed",
            OrderDate = new DateTime(2026, 11, 1),
            RecipientNameSnapshot = "Unit Buyer",
            RecipientPhoneSnapshot = "0900000000",
            ShippingAddress = "Unit address",
            FinalAmount = 100000
        };
        public List<ProductReview> Reviews { get; } = [];
        public List<DisputeTicket> Tickets { get; } = [];
        public List<Notification> Notifications { get; } = [];
        public List<AuditLog> Audits { get; } = [];
        public List<string> SavedFiles { get; } = [];
        public List<string> DeletedFiles { get; } = [];
        public Exception? SaveError { get; set; }
        public int UploadFailureAt { get; set; }
        public int Saves { get; private set; }
        public int Commits { get; private set; }
        public int UncommittedDisposals { get; private set; }

        public FeedbackStore() => AddItem(11, 1);

        public OrderItem AddItem(long id, long sellerId)
        {
            var seller = Order.SellerOrders.SingleOrDefault(s => s.SellerOrderId == sellerId);
            if (seller == null)
            {
                seller = new SellerOrder
                {
                    SellerOrderId = sellerId,
                    OrderId = 1,
                    Order = Order,
                    SellerOrderCode = $"UT-SO-{sellerId}",
                    SellerNameSnapshot = $"Farm {sellerId}",
                    Status = "Completed",
                    ReceivedAt = Clock.Now.UtcDateTime,
                    DeliveredAt = Clock.Now.UtcDateTime.AddHours(-1),
                    FarmerProfile = new FarmerProfile
                    {
                        UserId = 30 + sellerId,
                        VerificationStatus = "Approved"
                    }
                };
                Order.SellerOrders.Add(seller);
            }
            var item = new OrderItem
            {
                OrderItemId = id,
                ProductId = id,
                ProductNameSnapshot = $"Product {id}",
                Product = new Product
                {
                    ProductId = id,
                    ProductName = $"Product {id}",
                    Category = new Category { CategoryName = "Vegetables" }
                },
                SellerOrderId = sellerId,
                SellerOrder = seller,
                Quantity = 2,
                UnitSnapshot = "kg",
                UnitPriceSnapshot = 25000,
                SubTotal = 50000,
                ItemStatus = "Normal"
            };
            seller.OrderItems.Add(item);
            return item;
        }

        public OrderItem Item => Order.SellerOrders.First().OrderItems.First();
        public void Deliver()
        {
            Order.OrderStatus = "Delivered";
            foreach (var seller in Order.SellerOrders)
            {
                seller.Status = "Delivered";
                seller.ReceivedAt = null;
            }
        }

        public void Ship()
        {
            Order.OrderType = "Retail";
            Order.OrderStatus = "Shipping";
            foreach (var seller in Order.SellerOrders)
            {
                seller.Status = "Shipping";
                seller.ReceivedAt = null;
                seller.DeliveredAt = null;
            }
        }

        public void ExistingReview(long userId = 20)
        {
            Item.ProductReview = new ProductReview
            {
                ProductReviewId = 100,
                OrderItemId = Item.OrderItemId,
                UserId = userId,
                RatingStars = 4,
                Comment = "Original comment",
                IsPurchasedVerified = true,
                ReviewDate = Clock.Now.UtcDateTime.AddDays(-1),
                ModerationStatus = "Approved"
            };
        }

        public Task<Order?> GetOwnedOrderAsync(long userId, long orderId, CancellationToken ct) =>
            Task.FromResult<Order?>(Order.BuyerUserId == userId && Order.OrderId == orderId ? Order : null);
        public Task<Dictionary<long, string>> GetImagesAsync(long[] ids, CancellationToken ct) =>
            Task.FromResult(new Dictionary<long, string>());
        public void Add(ProductReview review) { review.ProductReviewId = 101; Reviews.Add(review); }
        public void Add(DisputeTicket ticket) { ticket.DisputeTicketId = 200 + Tickets.Count; Tickets.Add(ticket); }
        public void AddNotification(Notification notification) => Notifications.Add(notification);
        public void AddAudit(AuditLog audit) => Audits.Add(audit);
        public Task<ITransaction> BeginAsync(CancellationToken ct) =>
            Task.FromResult<ITransaction>(new Transaction(this));
        public Task SaveChangesAsync(CancellationToken ct)
        {
            Saves++;
            if (SaveError != null) throw SaveError;
            return Task.CompletedTask;
        }
        public Task<string> SaveAsync(long userId, FeedbackFile file, CancellationToken ct)
        {
            if (UploadFailureAt == SavedFiles.Count + 1) throw new InvalidDataException("Invalid image signature.");
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            var url = $"/api/orders/feedback-files/{userId}/{SavedFiles.Count + 1}{extension}";
            SavedFiles.Add(url);
            return Task.FromResult(url);
        }
        public void Delete(long userId, IEnumerable<string> urls) => DeletedFiles.AddRange(urls);
        public FeedbackDownload? OpenEvidence(long userId, string key) => null;
        public bool IsConflict(Exception exception) => exception is InvalidOperationException;

        private sealed class Transaction(FeedbackStore owner) : ITransaction
        {
            private bool committed;
            public Task CommitAsync(CancellationToken ct)
            {
                owner.Commits++;
                committed = true;
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync()
            {
                if (!committed) owner.UncommittedDisposals++;
                return ValueTask.CompletedTask;
            }
        }
    }
}
