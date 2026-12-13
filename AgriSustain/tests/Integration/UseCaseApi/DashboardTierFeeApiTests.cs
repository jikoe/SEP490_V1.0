using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Administration;
using AgriSustain.Application.DTOs.Complaints;
using AgriSustain.Application.DTOs.Finance;
using AgriSustain.Application.DTOs.Refunds;
using AgriSustain.Application.Services.Finance;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

/// <summary>UC-ADM-01, UC-ADM-09 and UC-FIN-05 through their controllers on SQL Server (Report 5.2 rows added 08/11/2026).</summary>
[Trait("Layer", "SqlIntegration")]
public sealed class DashboardTierFeeApiTests : IAsyncLifetime
{
    private ApiHost _api = null!;

    public async Task InitializeAsync() => _api = await ApiHost.StartAsync();

    public async Task DisposeAsync() => await _api.DisposeAsync();

    // ---------- UC-ADM-01 ----------

    [CommerceSqlFact(DisplayName = "[IT-ADM01-03] A Farmer cannot open the platform dashboard")]
    public async Task Dashboard_Farmer_Forbidden()
    {
        var response = await _api.As(_api.FarmerUserId, "Farmer").GetAsync("api/admin/dashboard");

        await ApiAssert.Status(response, HttpStatusCode.Forbidden);
        string body = await response.Content.ReadAsStringAsync();
        foreach (string metric in new[] { "gmv", "orders", "newUsers", "pendingWork", "pendingSummary" })
        {
            Assert.DoesNotContain($"\"{metric}\"", body, StringComparison.OrdinalIgnoreCase);
        }
        await ApiAssert.Status(await _api.Admin().GetAsync("api/admin/dashboard"), HttpStatusCode.OK);
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM01-04] A range longer than 12 months is a field error on To (MSG-DB-01)")]
    public async Task Dashboard_RangeAbove12Months_FieldError()
    {
        // Probe: if any dashboard query ran, the failing GMV section would be logged as unavailable.
        _api.FinanceMetricFails = true;

        var response = await _api.Admin().GetAsync("api/admin/dashboard?from=2026-01-01&to=2027-01-01");

        var problem = await ApiAssert.Status(response, HttpStatusCode.BadRequest);
        ApiAssert.HasFieldError(problem, "To");
        var toErrors = problem.GetProperty("errors").EnumerateObject()
            .Single(x => string.Equals(x.Name, "To", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal(AgriSustain.Application.Services.Administration.PlatformDashboardService.InvalidRangeMessage, Assert.Single(toErrors.EnumerateArray()).GetString());
        Assert.False(problem.TryGetProperty("gmv", out _));
        Assert.False(problem.TryGetProperty("orders", out _));
        // The range check stops the request before the dashboard queries: the GMV probe never ran.
        Assert.DoesNotContain(_api.Logs.Lines, line => line.Contains("Platform dashboard section"));
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM01-05] GMV unavailable: the other sections load, GMV is null and named in Unavailable; the next refresh succeeds (MSG-DB-03)")]
    public async Task Dashboard_GmvFails_PartialThenRefreshRecovers()
    {
        _api.FinanceMetricFails = true;

        var partial = await ApiAssert.Status(await _api.Admin().GetAsync("api/admin/dashboard"), HttpStatusCode.OK);

        Assert.Equal(System.Text.Json.JsonValueKind.Null, partial.GetProperty("gmv").ValueKind);
        Assert.Equal(["Gmv"], partial.GetProperty("unavailable").EnumerateArray().Select(x => x.GetString()));
        foreach (string section in new[] { "orders", "newUsers", "pendingSummary", "pendingWork" })
        {
            Assert.NotEqual(System.Text.Json.JsonValueKind.Null, partial.GetProperty(section).ValueKind);
        }
        Assert.Contains(_api.Logs.Lines, line => line.Contains("Platform dashboard section unavailable: Gmv"));

        _api.FinanceMetricFails = false;
        _api.Clock.Advance(TimeSpan.FromSeconds(60));
        var refreshed = await ApiAssert.Status(await _api.Admin().GetAsync("api/admin/dashboard"), HttpStatusCode.OK);

        Assert.Equal(System.Text.Json.JsonValueKind.Number, refreshed.GetProperty("gmv").ValueKind);
        Assert.Empty(refreshed.GetProperty("unavailable").EnumerateArray());
    }

    // ---------- UC-ADM-09 ----------

    private static SubscriptionTierRequest Tier(string name) =>
        new(name, "Gói thử nghiệm", 30, 100_000, false, false, null);

    [CommerceSqlFact(DisplayName = "[IT-ADM09-02] Tier names are unique regardless of case (MSG-ST-02)")]
    public async Task Tier_DuplicateNameAnyCase_FieldError()
    {
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/admin/subscription-tiers", Tier("Gói Vàng")),
            HttpStatusCode.OK);

        var duplicate = await _api.Admin().PostAsJsonAsync("api/admin/subscription-tiers", Tier("gói vàng"));

        var problem = await ApiAssert.Problem(duplicate, HttpStatusCode.BadRequest, "TIER_DUPLICATE");
        ApiAssert.HasFieldError(problem, "Name");
        // MSG-ST-02 under the Name field: "A subscription tier named {Name} already exists."
        string nameError = problem.GetProperty("errors").EnumerateObject()
            .Single(x => string.Equals(x.Name, "Name", StringComparison.OrdinalIgnoreCase)).Value.EnumerateArray().Single().GetString()!;
        Assert.Matches("^Đã có gói tên (Gói Vàng|gói vàng)\\.$", nameError);
        await using var db = _api.Open();
        Assert.Equal("Gói Vàng", Assert.Single(await db.B2bsubscriptionPackages.ToListAsync()).PackageName);
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM09-05] Editing a purchased tier changes the tier only; the active subscription keeps its snapshot (BR-ST-03)")]
    public async Task Tier_EditAfterPurchase_SubscriptionKeepsSnapshot()
    {
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/admin/subscription-tiers", Tier("Gói Kim Cương")),
            HttpStatusCode.OK);
        string version;
        long tierId;
        long subscriptionId;
        await using (var db = _api.Open())
        {
            var tier = await db.B2bsubscriptionPackages.SingleAsync();
            (tierId, version) = (tier.PackageId, tier.Version());
            var buyer = new User
            {
                Username = "wholesale5", Email = "wholesale5@example.test", FullName = "Wholesale", PasswordHash = "test-only",
                Role = "WholesaleBuyer", Status = "Active", IsEmailVerified = true, CreatedAt = ApiHost.T0.UtcDateTime
            };
            db.Users.Add(buyer);
            await db.SaveChangesAsync();
            var profile = new WholesaleBuyerProfile
            {
                UserId = buyer.UserId, CompanyName = "Test company", TaxCode = "0101234568",
                RepresentativeName = "Wholesale", BusinessAddress = "Test address", VerificationStatus = "Approved"
            };
            db.WholesaleBuyerProfiles.Add(profile);
            await db.SaveChangesAsync();
            var subscription = new B2bsubscription
            {
                WholesaleBuyerProfileId = profile.WholesaleBuyerProfileId, PackageId = tierId,
                StartDate = ApiHost.T0.UtcDateTime.AddDays(-5), EndDate = ApiHost.T0.UtcDateTime.AddDays(25),
                SubscriptionStatus = "Active", PriceSnapshot = 100_000, DurationDaysSnapshot = 30,
                TransactionLimitSnapshot = null, UnlocksFarmerDirectContactSnapshot = false,
                CanDownloadContractTemplateSnapshot = false
            };
            db.B2bsubscriptions.Add(subscription);
            await db.SaveChangesAsync();
            subscriptionId = subscription.B2bsubscriptionId;
        }

        var edited = new SubscriptionTierRequest("Gói Kim Cương", "Gói thử nghiệm", 60, 250_000, true, true, 10,
            Version: version);
        await ApiAssert.Status(await _api.Admin().PutAsJsonAsync($"api/admin/subscription-tiers/{tierId}", edited),
            HttpStatusCode.OK);

        await using var check = _api.Open();
        var savedTier = await check.B2bsubscriptionPackages.SingleAsync(x => x.PackageId == tierId);
        Assert.Equal((250_000m, 60, (int?)10), (savedTier.Price, savedTier.DurationDays, savedTier.TransactionLimit));
        var kept = await check.B2bsubscriptions.SingleAsync(x => x.B2bsubscriptionId == subscriptionId);
        Assert.Equal((100_000m, 30, (int?)null, false, false),
            (kept.PriceSnapshot, kept.DurationDaysSnapshot, kept.TransactionLimitSnapshot,
                kept.UnlocksFarmerDirectContactSnapshot, kept.CanDownloadContractTemplateSnapshot));
        Assert.Equal(ApiHost.T0.UtcDateTime.AddDays(25), kept.EndDate);
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM09-03] A tier with only an expired subscription still cannot be deleted (MSG-ST-05)")]
    public async Task Tier_WithPastSubscription_NotDeleted()
    {
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/admin/subscription-tiers", Tier("Gói Bạc")),
            HttpStatusCode.OK);
        string version;
        long tierId;
        await using (var db = _api.Open())
        {
            var tier = await db.B2bsubscriptionPackages.SingleAsync();
            (tierId, version) = (tier.PackageId, tier.Version());
            var buyer = new User
            {
                Username = "wholesale", Email = "wholesale@example.test", FullName = "Wholesale", PasswordHash = "test-only",
                Role = "WholesaleBuyer", Status = "Active", IsEmailVerified = true, CreatedAt = ApiHost.T0.UtcDateTime
            };
            db.Users.Add(buyer);
            await db.SaveChangesAsync();
            var profile = new WholesaleBuyerProfile
            {
                UserId = buyer.UserId, CompanyName = "Test company", TaxCode = "0101234567",
                RepresentativeName = "Wholesale", BusinessAddress = "Test address", VerificationStatus = "Approved"
            };
            db.WholesaleBuyerProfiles.Add(profile);
            await db.SaveChangesAsync();
            db.B2bsubscriptions.Add(new B2bsubscription
            {
                WholesaleBuyerProfileId = profile.WholesaleBuyerProfileId, PackageId = tierId,
                StartDate = ApiHost.T0.UtcDateTime.AddDays(-60), EndDate = ApiHost.T0.UtcDateTime.AddDays(-30),
                SubscriptionStatus = "Expired", PriceSnapshot = 100_000
            });
            await db.SaveChangesAsync();
        }

        var response = await _api.Admin().PostAsJsonAsync($"api/admin/subscription-tiers/{tierId}/delete",
            new SubscriptionTierChangeRequest(true, version));

        var problem = await ApiAssert.Problem(response, HttpStatusCode.Conflict, "TIER_PURCHASED");
        // MSG-ST-05: "Tier {Name} has been purchased, so it cannot be deleted. Deactivate it instead."
        Assert.Equal("Gói Gói Bạc đã có người mua nên không thể xóa. Hãy ngừng kích hoạt gói thay vì xóa.",
            problem.GetProperty("title").GetString());
        await using var check = _api.Open();
        Assert.Equal(tierId, Assert.Single(await check.B2bsubscriptionPackages.ToListAsync()).PackageId);
        Assert.Equal(tierId, Assert.Single(await check.B2bsubscriptions.ToListAsync()).PackageId);
        Assert.DoesNotContain(await check.AuditLogs.Select(log => log.Action).ToListAsync(), action => action == "DeleteTier");
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM09-04] A Retail customer cannot open tier management")]
    public async Task Tiers_RetailCustomer_Forbidden()
    {
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/admin/subscription-tiers", Tier("Gói Vàng")),
            HttpStatusCode.OK);

        var response = await _api.Buyer().GetAsync("api/admin/subscription-tiers");

        await ApiAssert.Status(response, HttpStatusCode.Forbidden);
        Assert.DoesNotContain("Gói Vàng", await response.Content.ReadAsStringAsync());
        var adminView = await _api.Admin().GetAsync("api/admin/subscription-tiers");
        await ApiAssert.Status(adminView, HttpStatusCode.OK);
        Assert.Contains("Gói Vàng", await adminView.Content.ReadAsStringAsync());
    }

    // ---------- UC-FIN-05 ----------

    private async Task<long> CommissionTypeAsync()
    {
        await using var db = _api.Open();
        var type = new FeeType
        {
            FeeCode = "PLATFORM_COMMISSION", FeeName = "Hoa hồng nền tảng", FeeGroup = FeeType.GroupPlatformCommission,
            RefundMode = FeeType.RefundProportional, Status = FeeType.StatusActive, CreatedAt = ApiHost.T0.UtcDateTime
        };
        db.FeeTypes.Add(type);
        await db.SaveChangesAsync();
        return type.FeeTypeId;
    }

    private async Task<string> PolicyVersionAsync(long policyId)
    {
        await using var db = _api.Open();
        return PlatformFeeService.VersionOf(await db.FeePolicies.SingleAsync(x => x.FeePolicyId == policyId));
    }

    [CommerceSqlFact(DisplayName = "[IT-FIN05-02] Finance drafts and submits a policy; only the Administrator approves it")]
    public async Task Policy_DraftSubmitApprove_OnlyAdministratorApproves()
    {
        long typeId = await CommissionTypeAsync();
        var today = DateOnly.FromDateTime(ApiHost.T0.UtcDateTime.AddHours(7));
        var input = new FeePolicyInput(FeePolicy.MethodPercentage, FeePolicy.BaseItemSubtotal, 5, null, null, null,
            "Retail", true, null, today.AddDays(1), null, "Phí hoa hồng 5%");

        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/fees/{typeId}/policies",
            new NewPolicyRequest(input, Submit: false)), HttpStatusCode.OK);
        long policyId;
        await using (var db = _api.Open())
        {
            var draft = await db.FeePolicies.SingleAsync(x => x.FeeTypeId == typeId);
            Assert.Equal(FeePolicy.ApprovalDraft, draft.ApprovalStatus);
            policyId = draft.FeePolicyId;
        }
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/fees/policies/{policyId}/submit",
            new PolicyActionRequest(await PolicyVersionAsync(policyId))), HttpStatusCode.OK);

        var byFinance = await _api.Finance().PostAsJsonAsync($"api/finance/fees/policies/{policyId}/approve",
            new PolicyActionRequest(await PolicyVersionAsync(policyId)));
        var byAdmin = await _api.Admin().PostAsJsonAsync($"api/finance/fees/policies/{policyId}/approve",
            new PolicyActionRequest(await PolicyVersionAsync(policyId)));

        await ApiAssert.Status(byFinance, HttpStatusCode.Forbidden);
        await ApiAssert.Status(byAdmin, HttpStatusCode.OK);
        await using var check = _api.Open();
        var policy = await check.FeePolicies.SingleAsync(x => x.FeePolicyId == policyId);
        Assert.Equal(FeePolicy.ApprovalApproved, policy.ApprovalStatus);
        Assert.Equal(FeePolicy.StateScheduled, policy.State(today));
        var actions = await check.AuditLogs.Where(x => x.EntityType == PlatformFeeService.AuditFeePolicy && x.EntityId == policyId)
            .OrderBy(x => x.AuditLogId).Select(x => x.Action).ToListAsync();
        Assert.Equal(3, actions.Count);
        Assert.Equal(("CreateFeePolicy", "SubmitFeePolicy"), (actions[0], actions[1]));
        Assert.StartsWith("Approve", actions[2], StringComparison.Ordinal);
    }

    [CommerceSqlFact(DisplayName = "[IT-FIN05-03] A completed partial refund reverses the refunded share of the fees (BR-FEE-08)")]
    public async Task PartialRefund_ReversesProportionalFeesOnly()
    {
        long commissionId = await CommissionTypeAsync();
        long tomatoItemId;
        await using (var db = _api.Open())
        {
            var now = ApiHost.T0.UtcDateTime;
            var commissionPolicy = new FeePolicy
            {
                FeeTypeId = commissionId, PolicyCode = "COM-5", Method = FeePolicy.MethodPercentage,
                CalculationBase = FeePolicy.BaseItemSubtotal, Rate = 5, OrderType = "Retail",
                EffectiveFrom = DateOnly.FromDateTime(now.AddDays(-30)), ApprovalStatus = FeePolicy.ApprovalApproved,
                Reason = "test", CreatedByUserId = _api.FinanceId, CreatedAt = now, RequestKey = "fee-com-5"
            };
            var service = new FeeType
            {
                FeeCode = "SERVICE_FIXED", FeeName = "Phí dịch vụ", FeeGroup = FeeType.GroupService,
                RefundMode = FeeType.RefundNone, Status = FeeType.StatusActive, CreatedAt = now
            };
            service.Policies.Add(new FeePolicy
            {
                PolicyCode = "SRV-1", Method = FeePolicy.MethodFixedPerOrder, CalculationBase = FeePolicy.BaseSellerOrderTotal,
                FixedAmount = 3_000, OrderType = "Retail", EffectiveFrom = DateOnly.FromDateTime(now.AddDays(-30)),
                ApprovalStatus = FeePolicy.ApprovalApproved, Reason = "test", CreatedByUserId = _api.FinanceId,
                CreatedAt = now, RequestKey = "fee-srv-1"
            });
            db.FeePolicies.Add(commissionPolicy);
            db.FeeTypes.Add(service);
            await db.SaveChangesAsync();
            var items = await db.OrderItems.Where(x => x.SellerOrderId == _api.SellerOrderId).ToListAsync();
            tomatoItemId = items.Single(x => x.ProductNameSnapshot == "Cà chua").OrderItemId;
            foreach (var item in items)
            {
                db.OrderItemFees.Add(new OrderItemFee
                {
                    OrderItemId = item.OrderItemId, FeeTypeId = commissionId, FeePolicyId = commissionPolicy.FeePolicyId,
                    FeeCode = "PLATFORM_COMMISSION", FeeGroup = FeeType.GroupPlatformCommission,
                    RefundMode = FeeType.RefundProportional, RateSnapshot = 5, BaseAmount = item.SubTotal,
                    Amount = item.SubTotal * 0.05m
                });
            }
            var servicePolicy = service.Policies.Single();
            db.OrderItemFees.Add(new OrderItemFee
            {
                OrderItemId = tomatoItemId, FeeTypeId = service.FeeTypeId, FeePolicyId = servicePolicy.FeePolicyId,
                FeeCode = "SERVICE_FIXED", FeeGroup = FeeType.GroupService, RefundMode = FeeType.RefundNone,
                BaseAmount = 200_000, Amount = 3_000
            });
            await db.SaveChangesAsync();
        }

        // Partial complaint refund: 5 kg of the 10 kg of spinach (UC-CS-01), then Finance completes it (UC-FIN-03).
        await ApiAssert.Status(await _api.Support().PostAsJsonAsync($"api/support/complaints/{_api.TicketId}/resolve",
            new ResolveComplaintRequest(ComplaintResolutions.PartialRefund, ComplaintParties.Seller,
                [new RefundItemRequest(_api.SpinachItemId, 5)], "Hỏng một nửa")), HttpStatusCode.OK);
        long refundId;
        await using (var db = _api.Open())
        {
            refundId = (await db.RefundTransactions.SingleAsync()).RefundTransactionId;
        }
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/start-transfer",
            new RefundTransferRequest(RefundTransaction.StatusPending)), HttpStatusCode.OK);
        await ApiAssert.Status(await _api.Finance().PostAsJsonAsync($"api/finance/refunds/{refundId}/complete",
            new CompleteRefundRequest(RefundMethods.GatewayRefund, "SEPAY-PARTIAL-01", null)), HttpStatusCode.OK);

        await using var check = _api.Open();
        var refund = await check.RefundTransactions.SingleAsync();
        // 5 of 10 kg of spinach after its 10 % voucher share: 5 × 15 000 × 0.9 = 67 500 ₫ of the 180 000 ₫ seller order.
        Assert.Equal(67_500m, refund.Amount);
        decimal share = refund.Amount / 180_000m;
        Assert.Equal(0.375m, share);
        var fees = await check.OrderItemFees.ToListAsync();
        foreach (var fee in fees.Where(x => x.RefundMode == FeeType.RefundProportional))
        {
            Assert.Equal(decimal.Round(fee.Amount * share, 0, MidpointRounding.AwayFromZero), fee.ReversedAmount);
        }
        var commission = fees.Where(x => x.FeeCode == "PLATFORM_COMMISSION").OrderBy(x => x.OrderItemId).ToList();
        Assert.Equal([(7_500m, 2_813m), (2_500m, 938m)], commission.Select(x => (x.Amount, x.ReversedAmount)));
        Assert.Equal(0m, fees.Single(x => x.FeeCode == "SERVICE_FIXED").ReversedAmount);
        // DBR-65: 0 <= ReversedAmount <= Amount; net fee kept = 10 000 - 3 751 commission + 3 000 service.
        Assert.All(fees, x => Assert.InRange(x.ReversedAmount, 0m, x.Amount));
        Assert.Equal(9_249m, fees.Sum(x => x.Amount - x.ReversedAmount));
    }

    [CommerceSqlFact(DisplayName = "[IT-FIN05-04] A Retail customer cannot open fee management")]
    public async Task Fees_RetailCustomer_Forbidden()
    {
        await CommissionTypeAsync();

        var buyer = await _api.Buyer().GetAsync("api/finance/fees");

        await ApiAssert.Status(buyer, HttpStatusCode.Forbidden);
        Assert.DoesNotContain("PLATFORM_COMMISSION", await buyer.Content.ReadAsStringAsync());
        // The same list opens for Finance Staff and the System Administrator.
        foreach (var allowed in new[] { _api.Finance(), _api.Admin() })
        {
            var response = await allowed.GetAsync("api/finance/fees");
            await ApiAssert.Status(response, HttpStatusCode.OK);
            Assert.Contains("PLATFORM_COMMISSION", await response.Content.ReadAsStringAsync());
        }
    }
}
