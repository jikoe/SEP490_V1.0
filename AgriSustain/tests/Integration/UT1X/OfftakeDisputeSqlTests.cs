using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

/// <summary>UC-WB-07 delivery dispute (DSP) settled between the two parties, with the buyer side of UC-WB-06.</summary>
public sealed class OfftakeDisputeSqlTests
{
    [CommerceSqlFact]
    public async Task PartiesDiscussDisputeAndMissedReplyOnlyMarksUnresolved()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        var now = fixture.Clock.GetUtcNow().UtcDateTime;

        // Buyer reports a shortage: one DSP case is opened for this shipment and the Farmer owes the first reply.
        var evidence = await Upload(client, $"{url}/evidence");
        using (var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
                   new OfftakeInspectionRequest([new(setup.ItemId, 10, 7)], "Ba kg dập hỏng khi nhận.", [evidence])))
            Assert.True(inspected.IsSuccessStatusCode, await inspected.Content.ReadAsStringAsync());
        var opened = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("Open", opened.DisplayStatus);
        Assert.Equal(setup.ShipmentId, opened.ShipmentId);
        Assert.Equal("Farmer", opened.AwaitingParty);
        Assert.Equal(now.AddHours(48), opened.ResponseDueAt);
        var ticketId = opened.Id;

        // There is no Customer Support escalation any more (UC-CS-03 removed).
        Assert.False((await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/discrepancies/{ticketId}/decision",
            new OfftakeDiscrepancyDecision(false, "Chuyển hỗ trợ xem xét.", null))).IsSuccessStatusCode);
        var support = fixture.As(setup.SupportId, "CustomerSupport");
        Assert.Equal(HttpStatusCode.NotFound, (await support.GetAsync("api/support/offtake-disputes")).StatusCode);

        // Only the contract parties can write on the case; a message may have no file.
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
        var message = Assert.Single(discussed.Messages);
        Assert.True(message.FromBuyer);
        Assert.Equal("Đề nghị nông dân giao bù 3 kg trong tuần.", message.Note);
        Assert.Equal(0, message.Files);
        Assert.Single(discussed.Evidence);

        // Accepting needs a Farmer reply; the buyer cannot settle alone.
        Assert.False((await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/discrepancies/{ticketId}/decision",
            new OfftakeDiscrepancyDecision(true, null, null))).IsSuccessStatusCode);

        // 48 hours pass without a Farmer reply: the case is only marked unresolved, quantities stay as recorded.
        await fixture.Edit(async db =>
        {
            var ticket = await db.DisputeTickets.Include(t => t.DisputeEvidences).SingleAsync(t => t.DisputeTicketId == ticketId);
            ticket.CreatedAt = now.AddHours(-49);
            foreach (var file in ticket.DisputeEvidences) file.SubmittedAt = now.AddHours(-49);
            foreach (var audit in await db.AuditLogs.Where(a => a.EntityId == setup.ContractId).ToListAsync())
                audit.OccurredAt = now.AddHours(-49);
        });
        var unresolved = (await Detail(client, url)).Discrepancies.Single();
        Assert.Equal("Unresolved", unresolved.DisplayStatus);
        Assert.Equal("Farmer", unresolved.AwaitingParty);
        await using var db = fixture.Open();
        Assert.NotEqual("Resolved", (await db.DisputeTickets.AsNoTracking().SingleAsync(t => t.DisputeTicketId == ticketId)).TicketStatus);
        Assert.False(await db.DisputeEvidences.AnyAsync(e => e.DisputeTicketId == ticketId && e.FileUrl == ""));
        Assert.False(await db.RefundTransactions.AnyAsync());
    }

    [CommerceSqlFact]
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

        // UC-WB-06: termination needs a reason and takes effect at once, without the Farmer's approval.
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

    [CommerceSqlFact]
    public async Task BuyerWithdrawsOwnViolationRequest()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        var proof = await Upload(client, $"{url}/evidence");
        using (var requested = await client.PostAsJsonAsync($"{url}/termination",
                   new OfftakeBuyerTerminationRequest("Violation", "Nông dân giao thiếu nhiều đợt liên tiếp.", null, null, [proof])))
            Assert.True(requested.IsSuccessStatusCode, await requested.Content.ReadAsStringAsync());

        using (var cancelled = await client.PostAsJsonAsync($"{url}/termination/cancel", new OfftakeTerminationCancel(null)))
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsJsonAsync($"{url}/termination/cancel", new OfftakeTerminationCancel(null))).StatusCode);

        await using var db = fixture.Open();
        Assert.Equal("Cancelled", (await db.ContractTerminationRequests.AsNoTracking()
            .SingleAsync(r => r.B2bcontractId == setup.ContractId)).RequestStatus);
        Assert.Equal("Active", (await db.B2bcontracts.AsNoTracking()
            .SingleAsync(c => c.B2bcontractId == setup.ContractId)).Status);
    }

    private sealed record Setup(long ContractId, long ShipmentId, long ItemId, long MilestoneId, long SupportId);

    [CommerceSqlFact]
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

    private static JsonElement Data(JsonElement root) => root.TryGetProperty("data", out var data) ? data : root;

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
