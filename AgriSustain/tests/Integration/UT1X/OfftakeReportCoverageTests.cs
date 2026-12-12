using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Domain.Entities;
using AgriSustain.Application.DTOs.Offtake;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed partial class OfftakeDisputeSqlTests
{
    [CommerceSqlTheory]
    [Trait("UseCase", "UC-WB-05")]
    [InlineData("missing-terms")]
    [InlineData("negative-quantity")]
    [InlineData("zero-price")]
    [InlineData("past-delivery")]
    [InlineData("unapproved-buyer")]
    public async Task InvalidOrUnapprovedProposal_HttpRejectsWithoutPersistence(string scenario)
    {
        await using var fixture = await CommerceDatabase.Create();
        await using (var db = fixture.Open()) {
            db.WholesaleBuyerProfiles.Add(new WholesaleBuyerProfile {
                UserId = fixture.BuyerId, CompanyName = "Buyer", TaxCode = "0123456789",
                RepresentativeName = "Buyer", BusinessAddress = "Test address",
                VerificationStatus = scenario == "unapproved-buyer" ? "Pending" : "Approved"
            });
            await db.SaveChangesAsync();
        }
        await using var basis = fixture.Open();
        long farmerId = await basis.Products.Where(p => p.ProductId == fixture.ProductId)
            .Select(p => p.FarmerProfileId).SingleAsync();
        var proposal = new OfftakeProposalRequest(Guid.NewGuid(), farmerId, fixture.ProductId,
            20, 25000, new(2026, 11, 1), new(2026, 12, 20), new(2026, 11, 20),
            string.Join("\n\n", new[] {1, 2, 3, 4, 6, 7, 8}.Select(n => $"Điều {n}: Điều khoản\nNội dung {n}")),
            "Thanh toán khi nhận");
        proposal = scenario switch {
            "missing-terms" => proposal with { DeliveryTerms = "" },
            "negative-quantity" => proposal with { Quantity = -1 },
            "zero-price" => proposal with { UnitPrice = 0 },
            "past-delivery" => proposal with { DeliveryDate = new(2026, 10, 1) },
            _ => proposal
        };
        using var response = await fixture.As(fixture.BuyerId, "WholesaleBuyer")
            .PostAsJsonAsync("api/b2b/contracts", proposal);
        Assert.Equal(scenario == "unapproved-buyer" ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest,
            response.StatusCode);
        await using var saved = fixture.Open();
        Assert.False(await saved.B2bcontracts.AnyAsync());
        Assert.False(await saved.ContractVersions.AnyAsync());
        Assert.False(await saved.ContractSignatures.AnyAsync());
        Assert.False(await saved.ContractMilestones.AnyAsync());
        Assert.False(await saved.Notifications.AnyAsync(n => n.RelatedRecordType == "B2BContract"));
    }

    [CommerceSqlFact]
    [Trait("UseCase", "UC-FIN-10")]
    [Trait("CaseId", "IT-FIN10-07")]
    public async Task LateDeposit_ReconciliationQueuesBuyerRefundOnlyOnce()
    {
        await using var fixture = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(fixture);
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var finance = new User { Username = "late-finance", Email = "late-finance@example.test", FullName = "Finance",
            PasswordHash = "test-only", Role = "FinanceStaff", Status = "Active", IsEmailVerified = true };
        var payment = new PaymentTransaction {
            B2bcontractId = setup.ContractId, ContractMilestoneId = setup.MilestoneId,
            Amount = 20000, PaymentPurpose = "ContractDeposit", PaymentType = "BankTransfer",
            PaymentStatus = "Unmatched", GatewayProvider = "SePay", PaidAt = now, RequestedAt = now,
            WebhookPayload = "{}", TransactionCode = "late-credit", RequestKey = "late-credit"
        };
        await fixture.Edit(async db => {
            db.Users.Add(finance);
            var contract = await db.B2bcontracts.SingleAsync(c => c.B2bcontractId == setup.ContractId);
            contract.Status = "Cancelled";
            contract.CancellationReason = "BuyerCancelled";
            db.PaymentTransactions.Add(payment);
        });
        var client = fixture.As(finance.UserId, "FinanceStaff");
        const string root = "api/finance/offtake-refunds/unapplied";
        var list = Data(await client.GetFromJsonAsync<JsonElement>(root));
        Assert.Equal(payment.PaymentTransactionId, Assert.Single(list.EnumerateArray()).GetProperty("id").GetInt64());
        var url = $"{root}/{payment.PaymentTransactionId}/confirm";
        using var invalid = await client.PostAsJsonAsync(url, new { note = " " });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var confirmed = await client.PostAsJsonAsync(url, new { note = "Đã đối soát cọc đến sau khi hủy." });
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        using var replay = await client.PostAsJsonAsync(url, new { note = "Đã đối soát cọc đến sau khi hủy." });
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        await using var saved = fixture.Open();
        Assert.Equal("Cancelled", (await saved.B2bcontracts.SingleAsync(c => c.B2bcontractId == setup.ContractId)).Status);
        Assert.Equal("Success", (await saved.PaymentTransactions.SingleAsync(p => p.PaymentTransactionId == payment.PaymentTransactionId)).PaymentStatus);
        var refund = Assert.Single(await saved.RefundTransactions.Where(r => r.PaymentTransactionId == payment.PaymentTransactionId).ToListAsync());
        Assert.Equal(20000, refund.Amount);
        Assert.Equal("Pending", refund.RefundStatus);
        Assert.False(refund.PaysFarmer);
        Assert.Empty(Data(await client.GetFromJsonAsync<JsonElement>(root)).EnumerateArray());
    }
}
