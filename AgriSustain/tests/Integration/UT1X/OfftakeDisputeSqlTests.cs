using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

/// <summary>UC-CS-03 Resolve Offtake Delivery Dispute, with the buyer side of UC-WB-07 and UC-WB-06.</summary>
public sealed class OfftakeDisputeSqlTests
{
    [CommerceSqlFact]
    public async Task SupportRequestsEvidenceThenDecidesFaultAndFinalQuantity()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";

        // Buyer records a shortage, then sends the ticket to Customer Support (UC-WB-07 AF5).
        var evidence = await Upload(client, $"{url}/evidence");
        using (var inspected = await client.PostAsJsonAsync($"{url}/shipments/{setup.ShipmentId}/inspection",
                   new OfftakeInspectionRequest([new(setup.ItemId, 10, 7, "Loại B")], "Ba kg dập hỏng khi nhận.", [evidence])))
            Assert.True(inspected.IsSuccessStatusCode, await inspected.Content.ReadAsStringAsync());
        var ticketId = (await Detail(client, url)).Discrepancies.Single().Id;
        using (var escalated = await client.PostAsJsonAsync(
                   $"{url}/shipments/{setup.ShipmentId}/discrepancies/{ticketId}/decision",
                   new OfftakeDiscrepancyDecision(false, "Nông dân chưa phản hồi, cần Support xem xét.", null)))
            Assert.True(escalated.IsSuccessStatusCode, await escalated.Content.ReadAsStringAsync());

        var afterEscalation = (await Detail(client, url)).Discrepancies.Single();
        var firstRequest = Assert.Single(afterEscalation.Requests);
        Assert.Equal("Farmer", firstRequest.Party);
        Assert.Equal(fixture.Clock.GetUtcNow().UtcDateTime.AddHours(48), firstRequest.DueAt);

        // The ticket is not part of the retail complaint list (UC-CS-01).
        await using (var db = fixture.Open())
        {
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == fixture.FarmerId
                && n.Content.Contains(OfftakeDisputeMessages.FirstResponse)));
        }

        var support = fixture.As(setup.SupportId, "CustomerSupport");
        var list = await support.GetFromJsonAsync<JsonElement>("api/support/offtake-disputes?status=WaitingEvidence");
        Assert.Equal(ticketId, list.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetInt64());
        var supportUrl = $"api/support/offtake-disputes/{ticketId}";

        // Deciding is blocked while the first response window is open.
        var decision = new OfftakeDisputeDecisionInput("Farmer", "Ảnh giao nhận cho thấy ba kg hư hỏng do đóng gói.",
            [new(setup.ItemId, 7)]);
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"{supportUrl}/decision", decision)).StatusCode);

        // Support asks the buyer too; the buyer answers on the same ticket.
        using (var asked = await support.PostAsJsonAsync($"{supportUrl}/evidence-requests",
                   new OfftakeDisputeEvidenceRequestInput("WholesaleBuyer", "Gửi biên bản giao nhận có chữ ký.")))
            Assert.True(asked.IsSuccessStatusCode, await asked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"{supportUrl}/evidence-requests",
            new OfftakeDisputeEvidenceRequestInput("WholesaleBuyer", "Gửi thêm ảnh lô hàng khi nhận."))).StatusCode);

        client = fixture.As(fixture.OtherBuyerId, "WholesaleBuyer");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
            new OfftakeDisputePartyEvidenceInput("Biên bản giao nhận có chữ ký hai bên.", [evidence]))).StatusCode);
        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var receipt = await Upload(client, $"{url}/evidence");
        using (var answered = await client.PostAsJsonAsync($"api/offtake/disputes/{ticketId}/evidence",
                   new OfftakeDisputePartyEvidenceInput("Biên bản giao nhận có chữ ký hai bên.", [receipt])))
            Assert.True(answered.IsSuccessStatusCode, await answered.Content.ReadAsStringAsync());

        // After the farmer's window passes, Support decides with the evidence received.
        await fixture.Edit(async db =>
        {
            var first = await db.DisputeEvidenceRequests.SingleAsync(r => r.DisputeTicketId == ticketId
                && r.RequestedPartyUserId == fixture.FarmerId);
            // DueAt is computed as RequestedAt + 48h.
            first.RequestedAt = fixture.Clock.GetUtcNow().UtcDateTime.AddHours(-49);
        });
        support = fixture.As(setup.SupportId, "CustomerSupport");
        using var detailResponse = await support.GetAsync(supportUrl);
        Assert.True(detailResponse.IsSuccessStatusCode, fixture.Errors.ToString());
        var detail = JsonDocument.Parse(await detailResponse.Content.ReadAsStringAsync()).RootElement;
        Assert.True(detail.GetProperty("canDecide").GetBoolean(), detail.ToString());
        Assert.Contains(detail.GetProperty("evidenceRequests").EnumerateArray(),
            r => r.GetProperty("status").GetString() == "Expired");
        Assert.Contains(detail.GetProperty("evidenceRequests").EnumerateArray(),
            r => r.GetProperty("status").GetString() == "Answered");

        Assert.Equal(HttpStatusCode.BadRequest, (await support.PostAsJsonAsync($"{supportUrl}/decision",
            decision with { Items = [new(setup.ItemId, 11)] })).StatusCode);
        using (var decided = await support.PostAsJsonAsync($"{supportUrl}/decision", decision))
            Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());
        // A repeated decision keeps the first result.
        Assert.Equal(HttpStatusCode.Conflict, (await support.PostAsJsonAsync($"{supportUrl}/decision",
            decision with { FaultParty = "WholesaleBuyer" })).StatusCode);

        client = fixture.As(fixture.BuyerId, "WholesaleBuyer");
        var after = await Detail(client, url);
        var ticket = after.Discrepancies.Single();
        Assert.Equal("Resolved", ticket.DisplayStatus);
        Assert.Equal("Farmer", ticket.FaultParty);
        Assert.Equal(7, after.Shipments.Single().Items.Single().Accepted);

        await using (var db = fixture.Open())
        {
            var milestone = await db.ContractMilestones.AsNoTracking().SingleAsync(m => m.ContractMilestoneId == setup.MilestoneId);
            Assert.Equal(7, milestone.AcceptedQuantity);
            Assert.Equal("PartiallyShipped", milestone.FulfillmentStatus);
            // A fault finding never creates a refund on its own.
            Assert.False(await db.RefundTransactions.AnyAsync());
            Assert.False(await db.DisputeEvidenceRequests.AnyAsync(r => r.DisputeTicketId == ticketId && r.RequestStatus == "Pending"));
        }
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

    private static async Task<OfftakeTrackingDetail> Detail(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<Result<OfftakeTrackingDetail>>(body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Data!;
    }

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
