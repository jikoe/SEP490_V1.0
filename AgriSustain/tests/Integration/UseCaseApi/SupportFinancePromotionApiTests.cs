using AgriSustain.Application.Services.Refunds;
using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Complaints;
using AgriSustain.Application.DTOs.Promotions;
using AgriSustain.Application.DTOs.Refunds;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

/// <summary>UC-CS-01, UC-FIN-03 and UC-PS-01 through their controllers on SQL Server.</summary>
[Trait("Layer", "SqlIntegration")]
public sealed class SupportFinancePromotionApiTests : IAsyncLifetime
{
    private ApiHost _api = null!;

    public async Task InitializeAsync() => _api = await ApiHost.StartAsync();

    public async Task DisposeAsync() => await _api.DisposeAsync();

    private string Complaint(long? ticketId = null) => $"api/support/complaints/{ticketId ?? _api.TicketId}";

    private static ResolveComplaintRequest Decision(string resolution, string fault = ComplaintParties.Seller) =>
        new(resolution, fault, null, "Hàng hỏng theo ảnh");

    /// <summary>An approved complaint refund; by default Finance has already started its transfer.</summary>
    private async Task<long> RefundRequestAsync(long? ticketId = null, bool startTransfer = true)
    {
        await ApiAssert.Status(await _api.Support().PostAsJsonAsync($"{Complaint(ticketId)}/resolve",
            Decision(ComplaintResolutions.FullRefund)), HttpStatusCode.OK);
        long refundId;
        await using (var db = _api.Open())
        {
            refundId = (await db.RefundTransactions.OrderByDescending(refund => refund.RefundTransactionId).FirstAsync())
                .RefundTransactionId;
        }

        if (startTransfer)
        {
            await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/start-transfer",
                new RefundTransferRequest(RefundTransaction.StatusPending)), HttpStatusCode.OK);
        }

        return refundId;
    }

    // ---------- UC-CS-01 ----------

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #05] Finance staff cannot open the complaint queue")]
    public async Task Complaints_Finance_Forbidden()
    {
        await ApiAssert.Status(await _api.Finance().GetAsync("api/support/complaints"), HttpStatusCode.Forbidden);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #06] Reject decision is stored, both parties notified, no refund")]
    public async Task Resolve_Reject_Persisted()
    {
        var response = await _api.Support().PostAsJsonAsync($"{Complaint()}/resolve",
            new ResolveComplaintRequest(ComplaintResolutions.RejectClaim, ComplaintParties.Buyer, null, "Không đủ bằng chứng"));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        await using var db = _api.Open();
        Assert.Equal(DisputeTicket.StatusRejected, (await db.DisputeTickets.SingleAsync()).TicketStatus);
        Assert.Empty(await db.RefundTransactions.ToListAsync());
        var notified = await db.Notifications.Select(notice => notice.UserId).ToListAsync();
        Assert.Contains(_api.OtherBuyerId, notified);
        Assert.Contains(_api.FarmerUserId, notified);
        Assert.Contains(await db.AuditLogs.ToListAsync(), log => log.Action == "ResolveComplaint");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #07] Two simultaneous decisions create exactly one refund")]
    public async Task Resolve_Concurrent_OneRefund()
    {
        using var first = _api.NewClient(_api.SupportId, "CustomerSupport");
        using var second = _api.NewClient(_api.SupportId, "CustomerSupport");
        var body = Decision(ComplaintResolutions.FullRefund);

        var responses = await Task.WhenAll(
            first.PostAsJsonAsync($"{Complaint()}/resolve", body),
            second.PostAsJsonAsync($"{Complaint()}/resolve", body));

        var statuses = responses.Select(response => response.StatusCode).OrderBy(status => status).ToArray();
        Assert.True(statuses.SequenceEqual([HttpStatusCode.OK, HttpStatusCode.Conflict]),
            $"Statuses: {string.Join(", ", statuses.Select(status => (int)status))}; bodies: "
                + string.Join(" | ", await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()))));
        await using var db = _api.Open();
        Assert.Single(await db.RefundTransactions.ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #08] Information request opens a 48-hour request and notifies the farmer")]
    public async Task RequestInfo_Seller_Persisted()
    {
        var response = await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info",
            new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng"));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        await using var db = _api.Open();
        var request = await db.DisputeEvidenceRequests.SingleAsync();
        Assert.Equal((_api.FarmerUserId, ApiHost.T0.UtcDateTime.AddHours(48)), (request.RequestedPartyUserId, request.DueAt!.Value));
        Assert.Equal(DisputeTicket.StatusWaitingInfo, (await db.DisputeTickets.SingleAsync()).TicketStatus);
        Assert.Contains(await db.Notifications.ToListAsync(), notice => notice.UserId == _api.FarmerUserId);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #09] A second open request to the same party is refused")]
    public async Task RequestInfo_Twice_Conflict()
    {
        var body = new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng");
        await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info", body);

        var again = await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info", body);

        await ApiAssert.Problem(again, HttpStatusCode.Conflict, "INFO_REQUEST_PENDING");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #10] Overdue processor auto-refunds when the seller stays silent for 48 hours")]
    public async Task Overdue_SellerSilent_AutoRefund()
    {
        await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info",
            new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng"));
        _api.Clock.Advance(TimeSpan.FromHours(48).Add(TimeSpan.FromMinutes(1)));

        var processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var scope);
        int resolved;
        using (scope)
        {
            resolved = await processor.ResolveOverdueAsync(default);
        }

        Assert.Equal(1, resolved);
        await using var db = _api.Open();
        Assert.Equal(DisputeTicket.StatusRefundPending, (await db.DisputeTickets.SingleAsync()).TicketStatus);
        Assert.Equal(180_000m, (await db.RefundTransactions.SingleAsync()).Amount);
        var audit = await db.AuditLogs.SingleAsync(log => log.Action == "AutoResolveComplaint");
        Assert.Null(audit.PerformedByUserId);
        Assert.StartsWith("Evidence Overdue", audit.Reason);
    }

    [CommerceSqlFact(DisplayName = "[IT-CS01-10] JOB-11 full refund: Pending refund, buyer/farmer/finance told in-app and by email, never decided twice")]
    public async Task Overdue_SellerSilent_NotifiesAllOnce()
    {
        await ApiAssert.Status(await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info",
            new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng")), HttpStatusCode.OK);
        _api.Clock.Advance(TimeSpan.FromHours(49));

        var processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var scope);
        int resolved;
        using (scope)
        {
            resolved = await processor.ResolveOverdueAsync(default);
        }

        Assert.Equal(1, resolved);
        await using var db = _api.Open();
        Assert.Equal(DisputeTicket.StatusRefundPending, (await db.DisputeTickets.SingleAsync()).TicketStatus);
        Assert.Equal(180_000m, (await db.RefundTransactions.SingleAsync()).Amount);
        var refund = await db.RefundTransactions.SingleAsync();
        Assert.Equal(("Pending", (long?)_api.TicketId), (refund.RefundStatus, refund.DisputeTicketId));
        // JOB-11: the RetailCustomer, the Farmer and, for a refund, Finance Staff are told in-app and by email.
        var notices = await db.Notifications.Where(n => n.SentAt >= ApiHost.T0.UtcDateTime.AddHours(48))
            .Select(n => new { n.UserId, n.DeliveryChannel }).ToListAsync();
        foreach (long user in new[] { _api.OtherBuyerId, _api.FarmerUserId, _api.FinanceId })
        {
            Assert.Contains(notices, n => n.UserId == user && n.DeliveryChannel == "InApp");
            Assert.Contains(notices, n => n.UserId == user && n.DeliveryChannel == "Email");
        }
        int noticeCount = await db.Notifications.CountAsync();

        // A second run does not decide the same complaint again.
        int again;
        var second = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var secondScope);
        using (secondScope)
        {
            again = await second.ResolveOverdueAsync(default);
        }
        Assert.Equal(0, again);
        await using var check = _api.Open();
        Assert.Single(await check.RefundTransactions.ToListAsync());
        Assert.Single(await check.AuditLogs.Where(log => log.Action == "AutoResolveComplaint").ToListAsync());
        Assert.Equal(noticeCount, await check.Notifications.CountAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT-CS01-11] JOB-11 decides at most 25 overdue complaints per run; the rest are decided on the next run")]
    public async Task Overdue_BatchOf25_RestOnNextRun()
    {
        var now = ApiHost.T0.UtcDateTime;
        await using (var db = _api.Open())
        {
            var farm = await db.FarmerProfiles.SingleAsync(x => x.UserId == _api.FarmerUserId);
            for (int i = 1; i <= 30; i++)
            {
                var order = new Order
                {
                    BuyerUserId = _api.OtherBuyerId, OrderCode = $"RC-CS01-11-{i:00}", OrderType = "Retail", OrderDate = now.AddDays(-3),
                    ShippingAddress = "Test address", OrderStatus = "Completed", RecipientNameSnapshot = "Buyer",
                    RecipientPhoneSnapshot = "0912345678", CheckoutRequestKey = Guid.NewGuid().ToString("D"),
                    TotalAmount = 50_000, FinalAmount = 50_000
                };
                var sellerOrder = new SellerOrder { FarmerProfileId = farm.FarmerProfileId, SellerOrderCode = $"SO-CS01-11-{i:00}",
                    Status = "Completed", Subtotal = 50_000, FinalAmount = 50_000, DeliveredAt = now.AddDays(-2) };
                order.SellerOrders.Add(sellerOrder);
                var ticket = new DisputeTicket { SubmittedByUserId = _api.OtherBuyerId, SellerOrder = sellerOrder, DisputeReason = "Damaged",
                    TicketStatus = DisputeTicket.StatusWaitingInfo, CreatedAt = now.AddDays(-2) };
                // Only the buyer was asked and did not answer within 48 hours: every request is past its deadline.
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest { RequestedPartyUserId = _api.OtherBuyerId,
                    RequestedByUserId = _api.SupportId, RequestedAt = now.AddHours(-49).AddMinutes(-i), DueAt = now.AddHours(-1).AddMinutes(-i),
                    RequestStatus = DisputeTicket.EvidenceRequestPending, Instructions = "Gửi ảnh" });
                db.Orders.Add(order);
                db.DisputeTickets.Add(ticket);
            }
            await db.SaveChangesAsync();
        }

        async Task<int> RunAsync()
        {
            var processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var scope);
            using (scope) return await processor.ResolveOverdueAsync(default);
        }
        async Task<(int Rejected, int Waiting)> CountAsync()
        {
            await using var db = _api.Open();
            var batch = db.DisputeTickets.Where(x => x.SellerOrder!.SellerOrderCode.StartsWith("SO-CS01-11-"));
            return (await batch.CountAsync(x => x.TicketStatus == DisputeTicket.StatusRejected),
                await batch.CountAsync(x => x.TicketStatus == DisputeTicket.StatusWaitingInfo));
        }

        Assert.Equal(25, await RunAsync());
        Assert.Equal((25, 5), await CountAsync());
        Assert.Equal(5, await RunAsync());
        Assert.Equal((30, 0), await CountAsync());
        Assert.Equal(0, await RunAsync());
        await using var check = _api.Open();
        Assert.Equal(30, await check.AuditLogs.CountAsync(log => log.Action == "AutoResolveComplaint"));
        Assert.Empty(await check.RefundTransactions.ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #11] Evidence that does not belong to the ticket is not served")]
    public async Task Evidence_NotOnTicket_NotFound()
    {
        var response = await _api.Support().GetAsync($"{Complaint()}/evidence/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #12] Approved refund snapshots the buyer's default account and queues MSG-RF-07")]
    public async Task Resolve_FullRefund_SnapshotsAccountAndQueuesEmail()
    {
        await ApiAssert.Status(await _api.Support().PostAsJsonAsync($"{Complaint()}/resolve",
            Decision(ComplaintResolutions.FullRefund)), HttpStatusCode.OK);

        await using var db = _api.Open();
        var refund = await db.RefundTransactions.SingleAsync();
        Assert.Equal(("VCB", "0071000222222", "BUYER TWO"),
            (refund.ReceiverBankCode, refund.ReceiverAccountNumber, refund.ReceiverAccountHolder));
        Assert.Equal(ApiHost.T0.UtcDateTime, refund.ReceiverAccountProvidedAt);
        var email = await db.Notifications.SingleAsync(notice => notice.DeliveryChannel == "Email"
            && notice.NotificationType == "RefundEmail");
        Assert.Equal((_api.OtherBuyerId, "RefundEmail", "Pending"), (email.UserId, email.NotificationType, email.DeliveryStatus));
        Assert.Contains("180.000", email.Content.Replace(",", "."));
        // UC-CS-01 Step 9: the decision result is also emailed to the buyer and the farmer.
        var decisionEmails = await db.Notifications.Where(notice => notice.NotificationType == "ComplaintEmail")
            .Select(notice => notice.UserId).ToListAsync();
        Assert.Contains(_api.OtherBuyerId, decisionEmails);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-CS-01 #13] The complaint list shows the open evidence deadline")]
    public async Task Search_ShowsEvidenceDeadline()
    {
        await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info",
            new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng"));

        var json = await ApiAssert.Status(await _api.Support().GetAsync("api/support/complaints"), HttpStatusCode.OK);

        var item = json.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(ApiHost.T0.UtcDateTime.AddHours(48), item.GetProperty("evidenceDueAt").GetDateTime().ToUniversalTime());
        Assert.False(item.GetProperty("evidenceComplete").GetBoolean());
        Assert.False(item.GetProperty("hasOverdueEvidence").GetBoolean());
    }

    // ---------- UC-FIN-03 ----------

    /// <summary>A contract terminated by agreement with a Pending deposit refund for the WholesaleBuyer (UC-WB-06 / UC-CS-02).</summary>
    private async Task<(long RefundId, long BuyerUserId, string ContractNumber)> TerminationRefundAsync()
    {
        await using var db = _api.Open();
        var now = ApiHost.T0.UtcDateTime;
        var buyer = new User
        {
            Username = "wholesale-term", Email = "wholesale-term@example.test", FullName = "Công ty Mua Sỉ",
            PasswordHash = "test-only", Role = "WholesaleBuyer", Status = "Active", IsEmailVerified = true, CreatedAt = now
        };
        db.Users.Add(buyer);
        await db.SaveChangesAsync();
        var contract = new B2bcontract
        {
            FarmerProfileId = await db.FarmerProfiles.Where(f => f.UserId == _api.FarmerUserId)
                .Select(f => f.FarmerProfileId).FirstAsync(),
            WholesaleBuyerProfile = new WholesaleBuyerProfile
            {
                UserId = buyer.UserId, CompanyName = "Công ty Mua Sỉ", TaxCode = "0101234569",
                RepresentativeName = "Buyer", BusinessAddress = "Depot", VerificationStatus = "Approved"
            },
            ContractNumber = "OFT-FIN03-TERM", Status = "Terminated", DigitalSignatureStatus = "FullySigned", SignedDate = now,
            CurrentVersionNo = 1, ValidFrom = new(2026, 10, 1), ValidUntil = new(2026, 11, 30), CreatedAt = now, DepositAmount = 500_000
        };
        var deposit = new PaymentTransaction
        {
            PaymentType = "BankTransfer", PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded",
            Amount = 500_000, TransactionCode = "fin03-term-deposit", RequestKey = "fin03-term-deposit",
            GatewayProvider = "Test", PaidAt = now, RequestedAt = now
        };
        contract.PaymentTransactions.Add(deposit);
        var termination = new ContractTerminationRequest
        {
            RequestedByUserId = buyer.UserId, Reason = "Hai bên thỏa thuận kết thúc sớm", RequestedAt = now,
            RequestStatus = "Approved", RequestKind = "Mutual", SettlementAmount = 300_000, ResolvedAt = now
        };
        contract.ContractTerminationRequest = termination;
        db.B2bcontracts.Add(contract);
        await db.SaveChangesAsync();
        var refund = new RefundTransaction
        {
            PaymentTransactionId = deposit.PaymentTransactionId,
            ContractTerminationRequestId = termination.ContractTerminationRequestId,
            ProcessedByUserId = buyer.UserId, RefundCode = "RF-FIN03-TERM", Amount = 300_000,
            Reason = "Hoàn cọc theo thỏa thuận chấm dứt", RefundStatus = RefundTransaction.StatusPending,
            RequestKey = "fin03-term-refund"
        };
        db.RefundTransactions.Add(refund);
        await db.SaveChangesAsync();
        return (refund.RefundTransactionId, buyer.UserId, contract.ContractNumber);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #16] A contract-termination refund is not in the Process Refund queue (it is a UC-FIN-10 ticket)")]
    public async Task Refunds_TerminationRefund_NotInProcessRefundQueue()
    {
        var (refundId, _, _) = await TerminationRefundAsync();

        var response = await _api.Finance().GetAsync("api/finance/refunds?pageSize=50");

        var body = await ApiAssert.Status(response, HttpStatusCode.OK);
        Assert.DoesNotContain(body.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("refundId").GetInt64() == refundId);
        await ApiAssert.Problem(await _api.Finance().GetAsync($"api/finance/refunds/{refundId}"),
            HttpStatusCode.NotFound, "REFUND_NOT_FOUND");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #17] Remind Customer of Process Refund does not act on a termination refund (UC-FIN-10)")]
    public async Task Refunds_TerminationRefund_RemindNotHandledHere()
    {
        var (refundId, buyerUserId, _) = await TerminationRefundAsync();

        var response = await _api.Finance().PostAsync($"api/finance/refunds/{refundId}/remind-account", null);

        await ApiAssert.Problem(response, HttpStatusCode.NotFound, "REFUND_NOT_FOUND");
        await using var db = _api.Open();
        Assert.Empty(await db.Notifications.Where(n => n.UserId == buyerUserId).ToListAsync());
        Assert.Empty(await db.AuditLogs.Where(log => log.Action == "RemindRefundAccount").ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #03] Customer support cannot open the refund queue")]
    public async Task Refunds_Support_Forbidden()
    {
        await ApiAssert.Status(await _api.Support().GetAsync("api/finance/refunds"), HttpStatusCode.Forbidden);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #04] A transfer reference already used is refused")]
    public async Task Complete_DuplicateReference_Conflict()
    {
        long firstRefund = await RefundRequestAsync();
        long secondTicket;
        await using (var db = _api.Open())
        {
            var sellerB = await db.SellerOrders.SingleAsync(order => order.SellerOrderCode == "SO-B");
            var ticket = new DisputeTicket
            {
                SubmittedByUserId = _api.OtherBuyerId, SellerOrderId = sellerB.SellerOrderId, DisputeReason = "Damaged",
                TicketStatus = DisputeTicket.StatusOpen, CreatedAt = ApiHost.T0.UtcDateTime
            };
            db.DisputeTickets.Add(ticket);
            await db.SaveChangesAsync();
            secondTicket = ticket.DisputeTicketId;
        }

        long secondRefund = await RefundRequestAsync(secondTicket);
        var transfer = new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-0001", null);

        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{firstRefund}/complete", transfer),
            HttpStatusCode.OK);
        var duplicate = await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{secondRefund}/complete", transfer);

        await ApiAssert.Problem(duplicate, HttpStatusCode.Conflict, "TRANSFER_REFERENCE_USED");
        await using var check = _api.Open();
        Assert.Equal(RefundTransaction.StatusProcessing,
            (await check.RefundTransactions.SingleAsync(refund => refund.RefundTransactionId == secondRefund)).RefundStatus);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #05] Transfer failure sets Failed, is audited and emails the buyer")]
    public async Task TransferFailed_Audited()
    {
        long refundId = await RefundRequestAsync();

        var response = await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/transfer-failed",
            new RefundTransferFailedRequest("Sai số tài khoản"));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        await using var db = _api.Open();
        Assert.Equal(RefundTransaction.StatusFailed, (await db.RefundTransactions.SingleAsync()).RefundStatus);
        var audit = await db.AuditLogs.SingleAsync(log => log.Action == "RefundTransferFailed");
        Assert.Equal("Sai số tài khoản", audit.Reason);
        Assert.True(await db.Notifications.AnyAsync(notice => notice.NotificationType == "RefundEmail"
            && notice.PayloadJson!.Contains(":failed:")));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #06] A completed refund cannot be completed again")]
    public async Task Complete_Twice_Conflict()
    {
        long refundId = await RefundRequestAsync();
        string url = $"api/finance/refunds/{refundId}/complete";
        await _api.Finance().PostAsJsonAsync(url, new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-0001", null));

        var again = await _api.Finance().PostAsJsonAsync(url, new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-0002", null));

        await ApiAssert.Problem(again, HttpStatusCode.Conflict, "REFUND_NOT_PENDING");
        await using var db = _api.Open();
        Assert.Single(await db.AuditLogs.Where(log => log.Action == "CompleteRefund").ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #07] Gateway refund completes the request and the seller order")]
    public async Task Complete_GatewayRefund_Completed()
    {
        long refundId = await RefundRequestAsync();

        var response = await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/complete",
            new CompleteRefundRequest(RefundMethods.GatewayRefund, "PAYOS-2026/10_01", null));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        await using var db = _api.Open();
        var refund = await db.RefundTransactions.SingleAsync();
        Assert.Equal((RefundTransaction.StatusCompleted, RefundMethods.GatewayRefund), (refund.RefundStatus, refund.RefundMethod));
        Assert.Equal("Refunded", (await db.SellerOrders.SingleAsync(order => order.SellerOrderId == _api.SellerOrderId)).Status);
        var notified = await db.Notifications.Where(notice => notice.NotificationType == "Refund")
            .Select(notice => notice.UserId).ToListAsync();
        Assert.Contains(_api.OtherBuyerId, notified);
        Assert.Contains(_api.FarmerUserId, notified);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #08] Refund search clamps paging")]
    public async Task Search_ClampsPaging()
    {
        var json = await ApiAssert.Status(await _api.Finance().GetAsync("api/finance/refunds?page=0&pageSize=500"),
            HttpStatusCode.OK);

        Assert.Equal((1, 100), (json.GetProperty("page").GetInt32(), json.GetProperty("pageSize").GetInt32()));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #09] Two finance users completing at once: one succeeds")]
    public async Task Complete_Concurrent_OneSucceeds()
    {
        long refundId = await RefundRequestAsync();
        using var first = _api.NewClient(_api.FinanceId, "FinanceStaff");
        using var second = _api.NewClient(_api.FinanceId, "FinanceStaff");
        string url = $"api/finance/refunds/{refundId}/complete";

        var responses = await Task.WhenAll(
            first.PostAsJsonAsync(url, new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-A", null)),
            second.PostAsJsonAsync(url, new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-B", null)));

        var statuses = responses.Select(response => response.StatusCode).OrderBy(status => status).ToArray();
        Assert.True(statuses.SequenceEqual([HttpStatusCode.OK, HttpStatusCode.Conflict]),
            $"Statuses: {string.Join(", ", statuses.Select(status => (int)status))}; bodies: "
                + string.Join(" | ", await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()))));
        await using var db = _api.Open();
        Assert.Single(await db.AuditLogs.Where(log => log.Action == "CompleteRefund").ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #10] Start Transfer needs the customer account and shows it masked")]
    public async Task StartTransfer_NoAccount_Blocked()
    {
        long refundId = await RefundRequestAsync(startTransfer: false);
        var detail = await ApiAssert.Status(await _api.Finance().GetAsync($"api/finance/refunds/{refundId}"), HttpStatusCode.OK);
        Assert.Equal("****2222", detail.GetProperty("receiverAccountMasked").GetString());
        Assert.True(detail.GetProperty("canStartTransfer").GetBoolean());
        await using (var db = _api.Open())
        {
            await db.RefundTransactions.Where(refund => refund.RefundTransactionId == refundId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(refund => refund.ReceiverBankCode, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountNumber, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountHolder, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountProvidedAt, (DateTime?)null));
        }

        var response = await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/start-transfer",
            new RefundTransferRequest(null));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "REFUND_ACCOUNT_MISSING");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #11] Cancel Transfer and Needs Reconciliation follow BR-RF-03")]
    public async Task CancelAndReconcile_StatusFlow()
    {
        long refundId = await RefundRequestAsync();
        string url = $"api/finance/refunds/{refundId}";

        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/cancel-transfer",
            new RefundTransferRequest(RefundTransaction.StatusProcessing)), HttpStatusCode.OK);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusPending)), HttpStatusCode.OK);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/needs-reconciliation",
            new RefundReconciliationRequest("Chưa thấy trên sao kê")), HttpStatusCode.OK);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/complete",
            new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-RECON-1", null)), HttpStatusCode.OK);

        var detail = await ApiAssert.Status(await _api.Finance().GetAsync(url), HttpStatusCode.OK);
        Assert.Equal(RefundTransaction.StatusCompleted, detail.GetProperty("refundStatus").GetString());
        var actions = detail.GetProperty("history").EnumerateArray().Select(row => row.GetProperty("action").GetString()).ToArray();
        Assert.Equal(["RequestCreated", "AccountProvided", "StartTransfer", "CancelTransfer", "StartTransfer",
            "NeedsReconciliation", "CompleteRefund"], actions);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #12] Transfer Again restarts a failed refund as a new attempt")]
    public async Task TransferAgain_AfterFailure_Processing()
    {
        long refundId = await RefundRequestAsync();
        string url = $"api/finance/refunds/{refundId}";
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/transfer-failed",
            new RefundTransferFailedRequest("Sai số tài khoản")), HttpStatusCode.OK);

        // The customer has not checked the account yet: Transfer Again is refused, Finance can remind.
        await ApiAssert.Problem(await _api.Finance().PostAsJsonAsync($"{url}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusFailed)), HttpStatusCode.Conflict, "REFUND_ACCOUNT_NOT_RECHECKED");
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/remind-account", new { }), HttpStatusCode.OK);
        await ApiAssert.Problem(await _api.Finance().PostAsJsonAsync($"{url}/remind-account", new { }),
            HttpStatusCode.Conflict, "REFUND_REMINDER_TOO_SOON");
        // The customer confirms the account again in UC-FIN-08 (this test host does not register that
        // use case, so its saved result is written directly: a newer ReceiverAccountProvidedAt).
        _api.Clock.Advance(TimeSpan.FromMinutes(5));
        await using (var setup = _api.Open())
        {
            var failed = await setup.RefundTransactions.SingleAsync();
            failed.ReceiverAccountProvidedAt = _api.Clock.GetUtcNow().UtcDateTime;
            await setup.SaveChangesAsync();
        }

        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusFailed)), HttpStatusCode.OK);

        await using var db = _api.Open();
        Assert.Equal(RefundTransaction.StatusProcessing, (await db.RefundTransactions.SingleAsync()).RefundStatus);
        var actions = await db.AuditLogs.Where(log => log.EntityType == "RefundTransaction")
            .OrderBy(log => log.AuditLogId).Select(log => log.Action).ToListAsync();
        Assert.Equal(["StartTransfer", "RefundTransferFailed", "RemindRefundAccount", "TransferAgain"], actions);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #13] A request changed by another user is refused (MSG-RF-04)")]
    public async Task StartTransfer_StaleScreen_Conflict()
    {
        long refundId = await RefundRequestAsync(startTransfer: false);

        var response = await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusFailed));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "REFUND_NOT_PENDING");
        await using var db = _api.Open();
        Assert.Equal(RefundTransaction.StatusPending, (await db.RefundTransactions.SingleAsync()).RefundStatus);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #14] Search filters by status and Vietnam creation date")]
    public async Task Search_StatusAndDate_Filtered()
    {
        await RefundRequestAsync();
        string day = ApiHost.T0.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd");
        string nextDay = ApiHost.T0.ToOffset(TimeSpan.FromHours(7)).AddDays(1).ToString("yyyy-MM-dd");

        var match = await ApiAssert.Status(await _api.Finance().GetAsync(
            $"api/finance/refunds?status=Processing&fromDate={day}&toDate={day}"), HttpStatusCode.OK);
        var later = await ApiAssert.Status(await _api.Finance().GetAsync(
            $"api/finance/refunds?fromDate={nextDay}"), HttpStatusCode.OK);
        var reversed = await _api.Finance().GetAsync($"api/finance/refunds?fromDate={nextDay}&toDate={day}");

        var item = match.GetProperty("items").EnumerateArray().Single();
        Assert.True(item.GetProperty("hasReceivingAccount").GetBoolean());
        Assert.Equal("Complaint", item.GetProperty("sourceType").GetString());
        Assert.Equal(0, later.GetProperty("total").GetInt32());
        await ApiAssert.Status(reversed, HttpStatusCode.BadRequest);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-FIN-03 #15] Success queues the buyer e-mail with only the last four digits")]
    public async Task Complete_QueuesMaskedEmail()
    {
        long refundId = await RefundRequestAsync();

        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/complete",
            new CompleteRefundRequest(RefundMethods.BankTransfer, "VCB-231026-778812", null)), HttpStatusCode.OK);

        await using var db = _api.Open();
        var email = await db.Notifications.SingleAsync(notice => notice.NotificationType == "RefundEmail"
            && notice.PayloadJson!.Contains(":completed:"));
        Assert.Equal((_api.OtherBuyerId, "Email", "Pending"), (email.UserId, email.DeliveryChannel, email.DeliveryStatus));
        Assert.Contains("2222", email.Content);
        Assert.DoesNotContain("0071000222222", email.Content);
        Assert.Contains("VCB-231026-778812", email.Content);
        var history = await db.AuditLogs.Where(log => log.EntityType == "RefundTransaction").Select(log => log.NewValue).ToListAsync();
        Assert.All(history, row => Assert.DoesNotContain("0071000222222", row));
    }

    // ---------- UC-PS-01 ----------

    private static SaveVoucherRequest Voucher(string code = " sale10 ", decimal value = 10, decimal min = 0, int limit = 100,
        int startDays = 0) =>
        new("Mùa vụ xanh", code, null, Domain.Entities.Voucher.TypePercentage, value, 50_000, min, limit, 1,
            ApiHost.T0.AddDays(startDays), ApiHost.T0.AddDays(30));

    private async Task<long> CreateVoucherAsync(SaveVoucherRequest? request = null)
    {
        var json = await ApiAssert.Status(await _api.Promotion().PostAsJsonAsync("api/promotions/vouchers", request ?? Voucher()),
            HttpStatusCode.OK);
        return json.GetProperty("voucherId").GetInt64();
    }

    private async Task<decimal> QuotedDiscountAsync(string code)
    {
        var quote = await _api.QuoteAsync(ApiHost.CheckoutInput(voucher: code));
        return quote.VoucherDiscount;
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #01] Create stores an upper-case platform voucher and audits it")]
    public async Task CreateVoucher_Persisted()
    {
        long id = await CreateVoucherAsync();

        await using var db = _api.Open();
        var voucher = await db.Vouchers.SingleAsync(candidate => candidate.VoucherId == id);
        Assert.Equal(("SALE10", (long?)null, 0), (voucher.VoucherCode, voucher.FarmerProfileId, voucher.UsedCount));
        Assert.Contains(await db.AuditLogs.ToListAsync(), log => log.Action == "CreateVoucher" && log.EntityId == id);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #02] Voucher code is unique regardless of case")]
    public async Task CreateVoucher_DuplicateCode_Conflict()
    {
        await CreateVoucherAsync();

        var response = await _api.Promotion().PostAsJsonAsync("api/promotions/vouchers", Voucher(code: "Sale10"));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "VOUCHER_CODE_EXISTS");
        await using var db = _api.Open();
        Assert.Single(await db.Vouchers.ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #03] Terms of a used voucher are locked")]
    public async Task UpdateVoucher_Used_TermsLocked()
    {
        long id = await CreateVoucherAsync();
        await using (var db = _api.Open())
        {
            await db.Vouchers.Where(voucher => voucher.VoucherId == id).ExecuteUpdateAsync(set => set.SetProperty(voucher => voucher.UsedCount, 1));
        }

        var response = await _api.Promotion().PutAsJsonAsync($"api/promotions/vouchers/{id}", Voucher(value: 15));

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "VOUCHER_TERMS_LOCKED");
        await using var check = _api.Open();
        Assert.Equal(10m, (await check.Vouchers.SingleAsync()).DiscountValue);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #04] Expired voucher cannot be reactivated")]
    public async Task ActivateVoucher_Expired_Rejected()
    {
        long id = await CreateVoucherAsync();
        await using (var db = _api.Open())
        {
            await db.Vouchers.Where(voucher => voucher.VoucherId == id).ExecuteUpdateAsync(set => set
                .SetProperty(voucher => voucher.IsActive, false)
                .SetProperty(voucher => voucher.EndDate, ApiHost.T0.UtcDateTime.AddDays(-1))
                .SetProperty(voucher => voucher.StartDate, ApiHost.T0.UtcDateTime.AddDays(-10)));
        }

        var response = await _api.Promotion().PostAsync($"api/promotions/vouchers/{id}/activate", null);

        await ApiAssert.Problem(response, HttpStatusCode.Conflict, "VOUCHER_CANNOT_REACTIVATE");
        await using var check = _api.Open();
        Assert.False((await check.Vouchers.SingleAsync()).IsActive);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #05] Unused scheduled voucher is deleted; used voucher cannot be deleted")]
    public async Task DeleteVoucher_UnusedRemoved_UsedKept()
    {
        long unused = await CreateVoucherAsync(Voucher(code: "UNUSED1", startDays: 1));
        long used = await CreateVoucherAsync(Voucher(code: "USED1", startDays: 1));
        await using (var db = _api.Open())
        {
            await db.Vouchers.Where(voucher => voucher.VoucherId == used).ExecuteUpdateAsync(set => set.SetProperty(voucher => voucher.UsedCount, 1));
        }

        await ApiAssert.Status(await _api.Promotion().DeleteAsync($"api/promotions/vouchers/{unused}"), HttpStatusCode.OK);
        await ApiAssert.Problem(await _api.Promotion().DeleteAsync($"api/promotions/vouchers/{used}"),
            HttpStatusCode.Conflict, "VOUCHER_CANNOT_DELETE");

        await using var check = _api.Open();
        Assert.False(await check.Vouchers.AnyAsync(voucher => voucher.VoucherId == unused));
        Assert.True(await check.Vouchers.AnyAsync(voucher => voucher.VoucherId == used));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #06] Retail customer cannot manage vouchers")]
    public async Task Vouchers_RetailCustomer_Forbidden()
    {
        await ApiAssert.Status(await _api.Buyer().GetAsync("api/promotions/vouchers"), HttpStatusCode.Forbidden);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #07] Farm voucher is not visible to platform promotion staff")]
    public async Task FarmVoucher_NotFound()
    {
        long farmVoucherId;
        await using (var db = _api.Open())
        {
            var voucher = new Voucher
            {
                VoucherCode = "FARM5", VoucherName = "Farm 5", DiscountType = Domain.Entities.Voucher.TypeFixedAmount, DiscountValue = 5_000,
                MinOrderAmount = 0, IsActive = true, FarmerProfileId = _api.FarmBId,
                StartDate = ApiHost.T0.UtcDateTime, EndDate = ApiHost.T0.UtcDateTime.AddDays(30)
            };
            db.Vouchers.Add(voucher);
            await db.SaveChangesAsync();
            farmVoucherId = voucher.VoucherId;
        }

        var response = await _api.Promotion().GetAsync($"api/promotions/vouchers/{farmVoucherId}");

        await ApiAssert.Problem(response, HttpStatusCode.NotFound, "VOUCHER_NOT_FOUND");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #08] Voucher created by promotion staff discounts the checkout quote")]
    public async Task Voucher_AppliedAtCheckout()
    {
        await CreateVoucherAsync();

        Assert.Equal(3_000m, await QuotedDiscountAsync("SALE10"));     // 10% of 2 kg × 15 000 ₫
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #09] Deactivated voucher is dropped at checkout with MSG116")]
    public async Task Voucher_Deactivated_DroppedAtCheckout()
    {
        long id = await CreateVoucherAsync();
        await ApiAssert.Status(await _api.Promotion().PostAsync($"api/promotions/vouchers/{id}/deactivate", null), HttpStatusCode.OK);

        var quote = await _api.QuoteAsync(ApiHost.CheckoutInput(voucher: "SALE10"));

        Assert.Equal(0m, quote.VoucherDiscount);
        Assert.StartsWith("MSG116", quote.Warning);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-PS-01 #10] Voucher at its usage limit is dropped at checkout")]
    public async Task Voucher_Depleted_DroppedAtCheckout()
    {
        long id = await CreateVoucherAsync(Voucher(limit: 1));
        await using (var db = _api.Open())
        {
            await db.Vouchers.Where(voucher => voucher.VoucherId == id).ExecuteUpdateAsync(set => set.SetProperty(voucher => voucher.UsedCount, 1));
        }

        var quote = await _api.QuoteAsync(ApiHost.CheckoutInput(voucher: "SALE10"));

        Assert.Equal(0m, quote.VoucherDiscount);
        Assert.StartsWith("MSG116", quote.Warning);
    }

    // ---------- Added 08/11/2026 for the proposed rows of Report 5.2 ----------

    [CommerceSqlFact(DisplayName = "[IT-CS01-10] JOB-11: a Farmer who misses the 48h evidence deadline loses the case")]
    public async Task Job11_FarmerMissedDeadline_FullRefundAndNotices()
    {
        await ApiAssert.Status(await _api.Support().PostAsJsonAsync($"{Complaint()}/request-info",
            new RequestComplaintInfoRequest(ComplaintParties.Seller, "Gửi ảnh lô hàng")), HttpStatusCode.OK);
        _api.Clock.Advance(TimeSpan.FromHours(49));
        var decidedAt = _api.Clock.GetUtcNow().UtcDateTime;

        var processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var scope);
        using (scope)
        {
            Assert.Equal(1, await processor.ResolveOverdueAsync(default));
        }

        await using var db = _api.Open();
        var ticket = await db.DisputeTickets.SingleAsync();
        Assert.Equal(DisputeTicket.StatusRefundPending, ticket.TicketStatus);
        Assert.Equal(RefundTransaction.StatusPending, (await db.RefundTransactions.SingleAsync()).RefundStatus);
        var notices = await db.Notifications.Where(n => n.SentAt >= decidedAt).ToListAsync();
        foreach (long userId in new[] { _api.OtherBuyerId, _api.FarmerUserId, _api.FinanceId })
        {
            Assert.Contains(notices, n => n.UserId == userId && n.DeliveryChannel == "InApp");
            Assert.Contains(notices, n => n.UserId == userId && n.DeliveryChannel == "Email");
        }
    }

    [CommerceSqlFact(DisplayName = "[IT-CS01-11] JOB-11 handles at most 25 overdue tickets per run")]
    public async Task Job11_ThirtyOverdue_TwentyFiveThenFive()
    {
        await using (var setup = _api.Open())
        {
            long sellerOrderB = await setup.SellerOrders.Where(x => x.SellerOrderCode == "SO-B")
                .Select(x => x.SellerOrderId).SingleAsync();
            var now = _api.Clock.GetUtcNow().UtcDateTime;
            for (int i = 0; i < 30; i++)
            {
                var ticket = new DisputeTicket
                {
                    SubmittedByUserId = _api.OtherBuyerId, SellerOrderId = sellerOrderB, DisputeReason = $"Overdue {i}",
                    TicketStatus = DisputeTicket.StatusWaitingInfo, CreatedAt = now.AddDays(-3)
                };
                // The buyer was asked and did not answer: an overdue buyer request rejects the claim.
                ticket.DisputeEvidenceRequests.Add(new DisputeEvidenceRequest
                {
                    RequestedPartyUserId = _api.OtherBuyerId, RequestedByUserId = _api.SupportId,
                    RequestedAt = now.AddHours(-50).AddMinutes(i), DueAt = now.AddHours(-2).AddMinutes(i),
                    RequestStatus = DisputeTicket.EvidenceRequestPending, Instructions = "Gửi ảnh"
                });
                setup.DisputeTickets.Add(ticket);
            }
            await setup.SaveChangesAsync();
        }

        int first, second, waitingAfterFirst;
        var processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out var scope);
        using (scope)
        {
            first = await processor.ResolveOverdueAsync(default);
        }
        await using (var db = _api.Open())
        {
            waitingAfterFirst = await db.DisputeTickets.CountAsync(x => x.TicketStatus == DisputeTicket.StatusWaitingInfo);
        }
        processor = _api.Service(sp => sp.GetRequiredService<IComplaintEvidenceTimeoutProcessor>(), out scope);
        using (scope)
        {
            second = await processor.ResolveOverdueAsync(default);
        }

        Assert.Equal((25, 5, 5), (first, waitingAfterFirst, second));
        await using var check = _api.Open();
        Assert.Equal(30, await check.DisputeTickets.CountAsync(x => x.TicketStatus == DisputeTicket.StatusRejected));
    }

    [CommerceSqlFact(DisplayName = "[IT-FIN03-14] Customer re-confirms the account (UC-FIN-08), then Finance transfers again")]
    public async Task TransferAgain_AfterCustomerConfirmsAccount_Processing()
    {
        long refundId = await RefundRequestAsync();
        string url = $"api/finance/refunds/{refundId}";
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"{url}/transfer-failed",
            new RefundTransferFailedRequest("Sai số tài khoản")), HttpStatusCode.OK);
        DateTime? before;
        await using (var db = _api.Open())
        {
            before = (await db.RefundTransactions.SingleAsync()).ReceiverAccountProvidedAt;
        }
        _api.Clock.Advance(TimeSpan.FromMinutes(5));

        var confirmed = await _api.As(_api.OtherBuyerId, "RetailCustomer").PutAsJsonAsync(
            $"api/profile/refunds/{refundId}/account",
            new ProvideRefundAccountRequest(true, null, null, null, true, false, null));
        await ApiAssert.Status(confirmed, HttpStatusCode.OK);
        var again = await _api.Finance().PostAsJsonAsync($"{url}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusFailed));

        await ApiAssert.Status(again, HttpStatusCode.OK);
        await using var check = _api.Open();
        var refund = await check.RefundTransactions.SingleAsync();
        Assert.Equal(RefundTransaction.StatusProcessing, refund.RefundStatus);
        Assert.True(refund.ReceiverAccountProvidedAt > before);
        var attempt = Assert.Single(await check.AuditLogs.Where(log => log.Action == "TransferAgain").ToListAsync());
        Assert.Equal(refundId, attempt.EntityId);
    }

    [CommerceSqlFact(DisplayName = "[IT-FIN03-15] Remind Customer on a Pending refund without an account: once per 24 hours (BR-RF-08)")]
    public async Task RemindAccount_PendingWithoutAccount_OncePer24Hours()
    {
        long refundId = await RefundRequestAsync(startTransfer: false);
        await using (var db = _api.Open())
        {
            await db.RefundTransactions.Where(refund => refund.RefundTransactionId == refundId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(refund => refund.ReceiverBankCode, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountNumber, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountHolder, (string?)null)
                    .SetProperty(refund => refund.ReceiverAccountProvidedAt, (DateTime?)null));
        }
        string url = $"api/finance/refunds/{refundId}/remind-account";
        async Task<(int Reminders, int Notices)> CountAsync()
        {
            await using var db = _api.Open();
            return (await db.AuditLogs.CountAsync(log => log.Action == "RemindRefundAccount" && log.EntityId == refundId),
                await db.Notifications.CountAsync(n => n.UserId == _api.OtherBuyerId));
        }
        var start = await CountAsync();

        var first = await ApiAssert.Status(await _api.Finance().PostAsync(url, null), HttpStatusCode.OK);
        var afterFirst = await CountAsync();
        var again = await _api.Finance().PostAsync(url, null);

        Assert.Equal("Đã nhắc khách hàng cung cấp hoặc kiểm tra tài khoản nhận hoàn tiền qua thông báo và email.",
            first.GetProperty("message").GetString());
        Assert.Equal((1, start.Notices + 2), afterFirst);
        await using (var db = _api.Open())
        {
            var sent = await db.Notifications.Where(n => n.UserId == _api.OtherBuyerId)
                .OrderByDescending(n => n.NotificationId).Take(2).Select(n => n.DeliveryChannel).ToListAsync();
            Assert.Contains("Email", sent);
            Assert.Contains(sent, channel => channel != "Email");
        }
        var tooSoon = await ApiAssert.Problem(again, HttpStatusCode.Conflict, "REFUND_REMINDER_TOO_SOON");
        Assert.Equal($"Đã nhắc khách hàng lúc {ApiHost.T0.UtcDateTime.AddHours(7):dd/MM/yyyy HH:mm}. "
            + "Mỗi yêu cầu chỉ được nhắc tối đa 1 lần trong 24 giờ.", tooSoon.GetProperty("title").GetString());
        Assert.Equal(afterFirst, await CountAsync());

        // Two-sided boundary of the 24-hour interval: 1 second before is refused, exactly 24 hours is allowed.
        _api.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        await ApiAssert.Problem(await _api.Finance().PostAsync(url, null), HttpStatusCode.Conflict, "REFUND_REMINDER_TOO_SOON");
        _api.Clock.Advance(TimeSpan.FromSeconds(1));
        await ApiAssert.Status(await _api.Finance().PostAsync(url, null), HttpStatusCode.OK);
        Assert.Equal((2, start.Notices + 4), await CountAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT-PS01-16] A refunded order does not give its voucher use back (BR-PV-10)")]
    public async Task Refund_DoesNotRestoreVoucherUse()
    {
        long voucherId;
        await using (var setup = _api.Open())
        {
            var order = await setup.Orders.SingleAsync(x => x.OrderCode == "RC-COMPLAINT");
            var voucher = new AgriSustain.Domain.Entities.Voucher
            {
                VoucherCode = "USED20", VoucherName = "Used", DiscountType = AgriSustain.Domain.Entities.Voucher.TypeFixedAmount, DiscountValue = 20_000,
                MinOrderAmount = 0, UsageLimit = 10, PerCustomerLimit = 1, UsedCount = 1, IsActive = true,
                StartDate = ApiHost.T0.UtcDateTime.AddDays(-5), EndDate = ApiHost.T0.UtcDateTime.AddDays(5)
            };
            voucher.VoucherRedemptions.Add(new VoucherRedemption
            {
                OrderId = order.OrderId, DiscountSnapshot = 20_000, Status = VoucherRedemptionStatus.Applied,
                ReservedAt = ApiHost.T0.UtcDateTime.AddDays(-2), AppliedAt = ApiHost.T0.UtcDateTime.AddDays(-2)
            });
            setup.Vouchers.Add(voucher);
            await setup.SaveChangesAsync();
            voucherId = voucher.VoucherId;
        }

        // Full order refund: both seller orders of RC-COMPLAINT go through UC-CS-01 → UC-FIN-03.
        long refundA = await RefundRequestAsync();
        long ticketB;
        await using (var db = _api.Open())
        {
            var sellerB = await db.SellerOrders.SingleAsync(order => order.SellerOrderCode == "SO-B");
            var ticket = new DisputeTicket
            {
                SubmittedByUserId = _api.OtherBuyerId, SellerOrderId = sellerB.SellerOrderId, DisputeReason = "Damaged",
                TicketStatus = DisputeTicket.StatusOpen, CreatedAt = ApiHost.T0.UtcDateTime
            };
            db.DisputeTickets.Add(ticket);
            await db.SaveChangesAsync();
            ticketB = ticket.DisputeTicketId;
        }
        long refundB = await RefundRequestAsync(ticketB);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundA}/complete",
            new CompleteRefundRequest(RefundMethods.GatewayRefund, "SEPAY-REFUND-01", null)), HttpStatusCode.OK);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundB}/complete",
            new CompleteRefundRequest(RefundMethods.GatewayRefund, "SEPAY-REFUND-02", null)), HttpStatusCode.OK);

        await using var check = _api.Open();
        Assert.All(await check.RefundTransactions.ToListAsync(), refund => Assert.Equal(RefundTransaction.StatusCompleted, refund.RefundStatus));
        Assert.Equal(280_000m, await check.RefundTransactions.SumAsync(refund => refund.Amount));
        Assert.Equal("Refunded", (await check.Orders.SingleAsync(x => x.OrderCode == "RC-COMPLAINT")).OrderStatus);
        var saved = await check.Vouchers.Include(x => x.VoucherRedemptions).SingleAsync(x => x.VoucherId == voucherId);
        Assert.Equal(1, saved.UsedCount);
        Assert.Equal(VoucherRedemptionStatus.Applied, Assert.Single(saved.VoucherRedemptions).Status);
    }
}
