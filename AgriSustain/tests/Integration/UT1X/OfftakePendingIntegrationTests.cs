using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.DTOs.Payouts;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

// Test-only SQL fault injection and observation; never registered by the application.
internal sealed class PendingSqlProbe : DbCommandInterceptor
{
    public bool FailNextContractRead;
    public int Writes;
    private void Inspect(DbCommand command)
    {
        if (Regex.IsMatch(command.CommandText, @"\b(INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase))
            Interlocked.Increment(ref Writes);
        if (FailNextContractRead && command.CommandText.Contains("B2BContract", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
        {
            FailNextContractRead = false;
            throw new TimeoutException("Test-only transient contract read timeout");
        }
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    { Inspect(command); return ValueTask.FromResult(result); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    { Inspect(command); return ValueTask.FromResult(result); }
}

public sealed partial class OfftakeDisputeSqlTests
{
    [CommerceSqlFact, Trait("UseCase", "UC-WB-05")]
    public async Task IT_WB05_07_BrowserCancelHasNoWrites_ConfirmPersistsReviewedTerms()
    {
        await using var f = await CommerceDatabase.Create();
        await ArrangeShippedContract(f);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "Client"))) root = root.Parent;
        Assert.NotNull(root);
        var original = await PendingCounts(f);
        f.PendingProbe.Writes = 0;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var bridge = builder.Build();
        bridge.Use(async (context, next) => {
            if (context.Request.Path == "/test-checkpoint")
            {
                await context.Response.WriteAsJsonAsync(new { counts = await PendingCounts(f), writes = f.PendingProbe.Writes });
                return;
            }
            if (!context.Request.Path.StartsWithSegments("/api")) { await next(context); return; }
            if (context.Request.Path == "/api/profile/business")
            {
                await using var db = f.Open();
                var p = await db.WholesaleBuyerProfiles.SingleAsync(x => x.UserId == f.BuyerId);
                await context.Response.WriteAsJsonAsync(new { p.CompanyName, p.RepresentativeName, p.BusinessAddress, p.TaxCode });
                return;
            }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength > 0)
            {
                request.Content = new StreamContent(context.Request.Body);
                request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(context.Request.ContentType!);
            }
            using var response = await f.As(f.BuyerId, "WholesaleBuyer").SendAsync(request);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            await response.Content.CopyToAsync(context.Response.Body);
        });
        bridge.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(root!.FullName, "Client")) });
        await bridge.StartAsync();
        try
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("AGRISUSTAIN_TEST_NODE") ?? "node")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
            start.ArgumentList.Add(Path.Combine(root.FullName, "tests", "Integration", "UT1X", "offtake-pending-browser.mjs"));
            start.ArgumentList.Add(bridge.Urls.Single());
            start.ArgumentList.Add(Path.Combine(root.FullName, "tests", "TestResults", "PendingIT-20261212"));
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch { process.Kill(entireProcessTree: true); throw; }
            Assert.True(process.ExitCode == 0, await stdout + "\n" + await stderr);
            using var result = JsonDocument.Parse((await stdout).Trim());
            Assert.Equal(0, result.RootElement.GetProperty("cancelWrites").GetInt32());
            var submitted = result.RootElement.GetProperty("submitted");
            var contractId = result.RootElement.GetProperty("contractId").GetInt64();
            await using var db = f.Open();
            var contract = await db.B2bcontracts.Include(c => c.ContractVersions).ThenInclude(v => v.ContractSignatures)
                .SingleAsync(c => c.B2bcontractId == contractId);
            Assert.Equal("PendingApproval", contract.Status);
            var version = Assert.Single(contract.ContractVersions);
            Assert.Equal(submitted.GetProperty("deliveryTerms").GetString(), version.TermsAndConditions);
            var signature = Assert.Single(version.ContractSignatures);
            Assert.Equal(f.BuyerId, signature.SignedByUserId);
            Assert.Equal("Confirmed", signature.ConfirmationStatus);
            Assert.NotEqual(original, await PendingCounts(f));
        }
        finally { await bridge.StopAsync(); }
    }

    private static OfftakeProposalRequest ValidPendingProposal(CommerceDatabase f, long farmerProfileId) =>
        new(Guid.NewGuid(), farmerProfileId, f.ProductId, 20, 25000,
            new(2026, 11, 1), new(2026, 12, 20), new(2026, 11, 20),
            string.Join("\n\n", new[] { 1, 2, 3, 4, 6, 7, 8 }
                .Select(n => $"Điều {n}: Điều khoản\n  Nội dung {n}")), "Thanh toán khi nhận", 100000);

    [CommerceSqlFact, Trait("UseCase", "UC-WB-05")]
    public async Task IT_WB05_05_InvalidHttpProposals_DoNotPersist()
    {
        await using var f = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(f);
        await using var before = f.Open();
        var farmer = await before.Products.Where(p => p.ProductId == f.ProductId).Select(p => p.FarmerProfileId).SingleAsync();
        var p = ValidPendingProposal(f, farmer);
        var original = await PendingCounts(f);
        var client = f.As(f.BuyerId, "WholesaleBuyer");
        foreach (var invalid in new[] { p with { DeliveryTerms = "" }, p with { Quantity = -1 },
                     p with { UnitPrice = 0 }, p with { DeliveryDate = new(2026, 10, 26) } })
        {
            using var response = await client.PostAsJsonAsync("api/b2b/contracts", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("MSG48", body);
            // RP3 7.3 AF1 specifies MSG48 and rejection; it does not prescribe an API field-error bag.
            Assert.Equal(original, await PendingCounts(f));
        }
    }

    [CommerceSqlFact, Trait("UseCase", "UC-WB-05")]
    public async Task IT_WB05_06_UnapprovedActors_ForbiddenWithoutWrites()
    {
        await using var f = await CommerceDatabase.Create();
        await ArrangeShippedContract(f);
        await using var db = f.Open();
        var farmer = await db.Products.Where(p => p.ProductId == f.ProductId).Select(p => p.FarmerProfileId).SingleAsync();
        var p = ValidPendingProposal(f, farmer);
        await f.Edit(async d => (await d.WholesaleBuyerProfiles.SingleAsync(x => x.UserId == f.BuyerId)).VerificationStatus = "Pending");
        var original = await PendingCounts(f);
        foreach (var role in new[] { "RetailCustomer", "WholesaleBuyer" })
        {
            f.PendingProbe.Writes = 0;
            using var response = await f.As(f.BuyerId, role).PostAsJsonAsync("api/b2b/contracts", p);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(0, f.PendingProbe.Writes);
            Assert.Equal(original, await PendingCounts(f));
        }
    }

    [CommerceSqlFact, Trait("UseCase", "UC-WB-05")]
    public async Task IT_WB05_08_SaveFailure_RollsBackAndReturnsMSG49()
    {
        await using var f = await CommerceDatabase.Create();
        await ArrangeShippedContract(f);
        await using var db = f.Open();
        var farmer = await db.Products.Where(p => p.ProductId == f.ProductId).Select(p => p.FarmerProfileId).SingleAsync();
        var original = await PendingCounts(f);
        var proposal = ValidPendingProposal(f, farmer);
        f.Failure.Armed = true;
        using var response = await f.As(f.BuyerId, "WholesaleBuyer").PostAsJsonAsync("api/b2b/contracts", proposal);
        var body = await response.Content.ReadAsStringAsync();
        // Check durability first, even if the error-message expectation fails.
        Assert.Equal(original, await PendingCounts(f));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("MSG49", body);
        using var error = JsonDocument.Parse(body);
        Assert.Equal("MSG49", error.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("Test-only", body);
        using var retry = await f.Client.PostAsJsonAsync("api/b2b/contracts", proposal);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-WB-07")]
    public async Task IT_WB07_05_DetailMilestonesInvoicesAndZeroWrites()
    {
        await using var f = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(f);
        await f.Edit(db => { db.Invoices.Add(new Invoice { ContractMilestoneId = setup.MilestoneId,
            InvoiceNumber = "OFT-INV-PENDING-TEST", IssuedAt = f.Clock.GetUtcNow().UtcDateTime,
            TotalAmount = 250000, InvoiceStatus = "Issued" }); return Task.CompletedTask; });
        var counts = await PendingCounts(f);
        f.PendingProbe.Writes = 0;
        using var response = await f.As(f.BuyerId, "WholesaleBuyer").GetAsync($"api/b2b/contracts/{setup.ContractId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = json.RootElement.GetProperty("data");
        var milestone = Assert.Single(data.GetProperty("milestones").EnumerateArray());
        Assert.Equal(setup.MilestoneId, milestone.GetProperty("id").GetInt64());
        var invoice = Assert.Single(data.GetProperty("invoices").EnumerateArray());
        Assert.Equal("OFT-INV-PENDING-TEST", invoice.GetProperty("number").GetString());
        Assert.Equal(250000m, invoice.GetProperty("amount").GetDecimal());
        Assert.Equal("Issued", invoice.GetProperty("status").GetString());
        Assert.Equal(f.Clock.GetUtcNow().UtcDateTime, invoice.GetProperty("issuedAt").GetDateTime());
        Assert.Equal(JsonValueKind.Null, invoice.GetProperty("dueAt").ValueKind);
        Assert.Equal(0, f.PendingProbe.Writes);
        Assert.Equal(counts, await PendingCounts(f));
        // RP3 11.3.2 lists invoice metadata; Download PDF belongs to the contract document.
    }

    [CommerceSqlFact, Trait("UseCase", "UC-WB-07")]
    public async Task IT_WB07_07_ReadTimeoutFriendlyErrorAndRetry()
    {
        await using var f = await CommerceDatabase.Create();
        var setup = await ArrangeShippedContract(f);
        var client = f.As(f.BuyerId, "WholesaleBuyer");
        var url = $"api/b2b/contracts/{setup.ContractId}";
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        f.PendingProbe.FailNextContractRead = true;
        using var failed = await client.GetAsync(url);
        var body = await failed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Contains("MSG126", body);
        Assert.DoesNotContain("Test-only", body);
        var restored = await Detail(client, url);
        Assert.Equal("OFTC-DISPUTE", restored.Code);
        Assert.Equal(setup.MilestoneId, Assert.Single(restored.Milestones).Id);
    }

    [CommerceSqlFact, Trait("UseCase", "UC-FIN-10")]
    public async Task IT_FIN10_06_NoUniqueDebit_ReconciliationRestoresSavedPlan()
    {
        await using var f = await CommerceDatabase.Create(payoutGateway: new NoDebitPendingGateway());
        var setup = await ArrangeShippedContract(f);
        long financeId = 0;
        var now = f.Clock.GetUtcNow().UtcDateTime;
        var payment = new PaymentTransaction { B2bcontractId = setup.ContractId, PaymentType = "BankTransfer",
            PaymentPurpose = "ContractDeposit", PaymentStatus = "Succeeded", Amount = 20000,
            TransactionCode = "pending-credit", RequestKey = "pending-credit", GatewayProvider = "Test", PaidAt = now, RequestedAt = now };
        await f.Edit(async db => {
            var finance = new User { Username="pending-finance", Email="pending-finance@example.test", FullName="Finance",
                PasswordHash="test-only", Role="FinanceStaff", Status="Active", IsEmailVerified=true };
            db.Users.Add(finance); db.PaymentTransactions.Add(payment);
            (await db.Users.SingleAsync(x => x.UserId == f.BuyerId)).Role = "WholesaleBuyer";
            (await db.UserBankAccounts.SingleAsync(x => x.UserId == f.BuyerId)).VerificationStatus = "Verified";
            await db.SaveChangesAsync(); financeId = finance.UserId;
        });
        var refund = new RefundTransaction { PaymentTransactionId=payment.PaymentTransactionId, ProcessedByUserId=f.BuyerId,
            RefundCode=$"OFD-{setup.ContractId}", RequestKey=$"OFD:{setup.ContractId}:{payment.PaymentTransactionId}",
            Reason="Hoàn tiền kiểm thử", Amount=5000, RefundStatus=RefundTransaction.StatusPending };
        await f.Edit(db => {db.RefundTransactions.Add(refund); return Task.CompletedTask;});
        using var confirmed = await f.As(f.BuyerId,"WholesaleBuyer").PostAsync($"api/b2b/offtake-refunds/{refund.RefundTransactionId}/confirm-account",null);
        Assert.True(confirmed.IsSuccessStatusCode,await confirmed.Content.ReadAsStringAsync());
        var financeClient=f.As(financeId,"FinanceStaff");
        var url=$"api/finance/offtake-refunds/{refund.RefundTransactionId}";
        using var qr=await financeClient.PostAsync(url+"/qr",null);
        Assert.True(qr.IsSuccessStatusCode,await qr.Content.ReadAsStringAsync());
        var before=await financeClient.GetStringAsync(url);
        using var check=await financeClient.PostAsync(url+"/check",null);
        Assert.True(check.IsSuccessStatusCode,await check.Content.ReadAsStringAsync());
        await using var saved=f.Open();
        Assert.Equal("NeedsReconciliation",(await saved.RefundTransactions.SingleAsync(x=>x.RefundTransactionId==refund.RefundTransactionId)).RefundStatus);
        using var beforeJson=JsonDocument.Parse(before);
        using var reopened=JsonDocument.Parse(await financeClient.GetStringAsync(url));
        Assert.Equal(beforeJson.RootElement.GetProperty("transfer").GetRawText(),
            reopened.RootElement.GetProperty("transfer").GetRawText());
        Assert.Equal("NeedsReconciliation", reopened.RootElement.GetProperty("status").GetString());
        Assert.StartsWith("OCR", reopened.RootElement.GetProperty("transfer").GetProperty("operationKey").GetString());
    }

    [CommerceSqlFact, Trait("UseCase", "UC-FIN-10")]
    public async Task IT_FIN10_07_LateCredit_OneRefundAndCancelledContract()
    {
        await using var f=await CommerceDatabase.Create();
        var setup=await ArrangeShippedContract(f);
        long financeId=0;
        var now=f.Clock.GetUtcNow().UtcDateTime;
        var payment=new PaymentTransaction { B2bcontractId=setup.ContractId, PaymentType="BankTransfer", PaymentPurpose="ContractDeposit",
            PaymentStatus="Unmatched", Amount=20000, TransactionCode="late-pending-test", RequestKey="late-pending-test",
            GatewayProvider="SePay", PaidAt=now, RequestedAt=now, WebhookPayload="{\"id\":123456}", ContractMilestoneId=setup.MilestoneId };
        await f.Edit(async db=>{
            var c=await db.B2bcontracts.SingleAsync(x=>x.B2bcontractId==setup.ContractId);
            c.Status="Cancelled";c.CancellationReason="DepositOverdue";
            var finance=new User { Username="late-finance",Email="late-finance@example.test", FullName="Finance", PasswordHash="test-only",
                Role="FinanceStaff",Status="Active",IsEmailVerified=true };
            db.Users.Add(finance);db.PaymentTransactions.Add(payment);await db.SaveChangesAsync();financeId=finance.UserId;
        });
        var client=f.As(financeId,"FinanceStaff");
        var url=$"api/finance/offtake-refunds/unapplied/{payment.PaymentTransactionId}/confirm";
        using var first=await client.PostAsJsonAsync(url,new {note="Đối soát khoản cọc đến sau hạn"});
        Assert.True(first.IsSuccessStatusCode,await first.Content.ReadAsStringAsync());
        using var repeated=await client.PostAsJsonAsync(url,new {note="Đối soát khoản cọc đến sau hạn"});
        Assert.Equal(HttpStatusCode.Conflict,repeated.StatusCode);
        await using var db=f.Open();
        Assert.Equal("Cancelled",(await db.B2bcontracts.SingleAsync(x=>x.B2bcontractId==setup.ContractId)).Status);
        var refund=Assert.Single(await db.RefundTransactions.Where(x=>x.PaymentTransactionId==payment.PaymentTransactionId).ToListAsync());
        Assert.Equal(20000m,refund.Amount);Assert.False(refund.PaysFarmer);Assert.Equal("Pending",refund.RefundStatus);
        Assert.Equal("Đối soát khoản cọc đến sau hạn", refund.Reason);
    }

    private static async Task<string> PendingCounts(CommerceDatabase f)
    {
        await using var db=f.Open();
        return string.Join(",",await db.B2bcontracts.CountAsync(),await db.ContractVersions.CountAsync(),
            await db.ContractSignatures.CountAsync(),await db.ContractMilestones.CountAsync(),await db.Notifications.CountAsync(),await db.Invoices.CountAsync());
    }
    private sealed class NoDebitPendingGateway:IPayoutGateway
    {
        public PayoutTransferPlan CreateQr(FarmerPayout p)=>new(p.PayoutCode,"VCB","Vietcombank","1234567890",
            p.RecipientBankCode!,p.RecipientAccountNumber!,p.NetAmount,default,"https://example.test/qr");
        public bool AuthenticateWebhook(string authorization,string alternateKey)=>false;
        public Task<PayoutGatewayLookup> GetTransferStatusAsync(PayoutTransferPlan p,CancellationToken ct)=>Task.FromResult(new PayoutGatewayLookup([],true,null));
    }
}
