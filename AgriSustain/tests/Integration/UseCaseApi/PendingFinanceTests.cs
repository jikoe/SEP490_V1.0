using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Finance;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

public sealed class PendingFinanceTests
{
    [CommerceSqlTheory,Trait("UseCase","UC-FIN-01")]
    [InlineData("Day")][InlineData("Month")][InlineData("Quarter")]
    public async Task Dashboard_UsesVietnamCalendarInclusiveStartExclusiveEnd(string period)
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var start=period switch {"Day"=>new DateTime(2027,4,9,17,0,0,DateTimeKind.Utc),
            "Month"=>new DateTime(2027,3,31,17,0,0,DateTimeKind.Utc),_=>new DateTime(2027,3,31,17,0,0,DateTimeKind.Utc)};
        var until=period switch {"Day"=>start.AddDays(1),"Month"=>start.AddMonths(1),_=>start.AddMonths(3)};
        db.Orders.AddRange(Order(api,start.AddTicks(-1),900000,"BEFORE"),Order(api,start,100000,"START"),
            Order(api,until.AddTicks(-1),200000,"LAST"),Order(api,until,800000,"AFTER"));
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var result=await api.Finance().GetFromJsonAsync<FinanceDashboardResponse>(
            $"api/finance/dashboard?period={period}&date=2027-04-10");
        Assert.Equal(start,result!.Period.From);Assert.Equal(until,result.Period.Until);
        Assert.Equal(300000m,result.Metrics["Gmv"]);
        Assert.Equal(0,api.Faults.Writes);
    }

    [CommerceSqlFact,Trait("UseCase","UC-FIN-01")]
    public async Task Dashboard_NetsRefundsSeparatesTaxSubscriptionPayoutAndLimitsPreview()
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var at=new DateTime(2026,10,25,4,0,0,DateTimeKind.Utc);
        var cancelled=Order(api,at,500000,"CANCELLED");cancelled.OrderStatus="Cancelled";db.Orders.Add(cancelled);
        var payment=await db.PaymentTransactions.SingleAsync();
        db.RefundTransactions.Add(new RefundTransaction {PaymentTransactionId=payment.PaymentTransactionId,
            ProcessedByUserId=api.FinanceId,RefundCode="RF-DASH",RequestKey="RF-DASH",Reason="Test refund",
            RefundStatus="Completed",Amount=20000,ProcessedAt=at});
        var farm=await db.FarmerProfiles.SingleAsync(f=>f.UserId==api.FarmerUserId);
        db.FarmerPayouts.Add(new FarmerPayout {FarmerProfileId=farm.FarmerProfileId,PayoutCode="PAYOUT-DASH",
            Amount=42000,NetAmount=42000,PayoutStatus="Pending",EligibleAt=at,RequestKey="payout-dash"});
        var profile=new WholesaleBuyerProfile {UserId=api.BuyerId,CompanyName="Dash buyer",TaxCode="0123456789",
            RepresentativeName="Buyer",BusinessAddress="Test address",VerificationStatus="Approved"};
        var package=new B2bsubscriptionPackage {PackageName="Dash package",Price=100000,DurationDays=30,IsActive=true};
        var subscription=new B2bsubscription {WholesaleBuyerProfile=profile,Package=package,
            StartDate=at,EndDate=at.AddDays(30),SubscriptionStatus="Active",PriceSnapshot=100000,DurationDaysSnapshot=30};
        db.PaymentTransactions.Add(new PaymentTransaction {B2bsubscription=subscription,Amount=100000,PaymentPurpose="SubscriptionPayment",
            TransactionCode="SUB-DASH",RequestKey="SUB-DASH",GatewayProvider="SePay",PaymentType="Transfer",PaymentStatus="Success",PaidAt=at,RequestedAt=at});
        var types=new List<FeeType>();
        foreach(var group in new[]{FeeType.GroupPlatformCommission,FeeType.GroupTaxWithholding}) {
            var type=new FeeType {FeeCode=group==FeeType.GroupTaxWithholding?"DASH_TAX":"DASH_FEE",FeeName="Dash fee",
                FeeGroup=group,RefundMode=FeeType.RefundProportional,Status="Active",CreatedAt=at};
            type.Policies.Add(new FeePolicy {PolicyCode=type.FeeCode,Method="Percentage",CalculationBase="ItemSubtotal",
                Rate=5,OrderType="Retail",EffectiveFrom=new(2026,1,1),ApprovalStatus="Approved",Reason="test",
                CreatedByUserId=api.FinanceId,CreatedAt=at,RequestKey=type.FeeCode});types.Add(type);db.FeeTypes.Add(type);
        }
        await db.SaveChangesAsync();
        foreach(var type in types)db.OrderItemFees.Add(new OrderItemFee {OrderItemId=api.SpinachItemId,FeeTypeId=type.FeeTypeId,
            FeePolicyId=type.Policies.Single().FeePolicyId,FeeCode=type.FeeCode,FeeGroup=type.FeeGroup,
            RefundMode=FeeType.RefundProportional,BaseAmount=150000,Amount=type.FeeGroup==FeeType.GroupTaxWithholding?3000:10000,
            ReversedAmount=type.FeeGroup==FeeType.GroupTaxWithholding?0:2000});
        // Pending order requests populate the independent reconciliation preview.
        for(int i=0;i<10;i++)db.PaymentTransactions.Add(new PaymentTransaction {OrderId=payment.OrderId,
            Amount=1,PaymentPurpose="RetailOrderPayment",PaymentType="Transfer",PaymentStatus="Pending",
            GatewayProvider="SePay",TransactionCode=$"DASH-{i}",RequestKey=$"DASH-{i}",RequestedAt=at});
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var result=await api.Finance().GetFromJsonAsync<FinanceDashboardResponse>("api/finance/dashboard?period=Day&date=2026-10-25");
        Assert.Empty(result!.Unavailable);Assert.Equal(260000m,result.Metrics["Gmv"]);
        Assert.Equal(20000m,result.Metrics["Refunds"]);Assert.Equal(8000m,result.Metrics["PlatformFees"]);
        Assert.Equal(3000m,result.Metrics["TaxWithheld"]);Assert.Equal(100000m,result.Metrics["Subscriptions"]);
        Assert.Equal(42000m,result.Metrics["PendingPayouts"]);Assert.Equal(10,result.TransactionsToProcess);
        Assert.Equal(3,result.PendingTransactions!.Count);
        var records=await api.Finance().GetFromJsonAsync<AgriSustain.Application.Common.PagedResponse<FinanceRecord>>(
            "api/finance/dashboard/records?metric=PlatformFees&period=Day&date=2026-10-25");
        Assert.Equal(8000m,Assert.Single(records!.Items).Amount);Assert.Equal(0,api.Faults.Writes);
    }

    [CommerceSqlFact,Trait("UseCase","UC-FIN-01")]
    public async Task Dashboard_ValidatesQueriesProtectsRolesAndRecoversOneMetric()
    {
        await using var api=await ApiHost.StartAsync();
        foreach(string query in new[]{"?period=Decade","/records?metric=unknown","/records?metric=Gmv&page=-1"}) {
            using var invalid=await api.Finance().GetAsync("api/finance/dashboard"+query);Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
        }
        foreach(string suffix in new[]{"","/records?metric=Gmv"}) {
            using var anonymous=await api.Anonymous().GetAsync("api/finance/dashboard"+suffix);Assert.Equal(HttpStatusCode.Unauthorized,anonymous.StatusCode);
            using var buyer=await api.Buyer().GetAsync("api/finance/dashboard"+suffix);Assert.Equal(HttpStatusCode.Forbidden,buyer.StatusCode);
        }
        await using(var db=api.Open()) {var user=await db.Users.SingleAsync(u=>u.UserId==api.FinanceId);user.Status="Suspended";await db.SaveChangesAsync();}
        using(var inactive=await api.Finance().GetAsync("api/finance/dashboard"))Assert.Equal(HttpStatusCode.Unauthorized,inactive.StatusCode);
        await using(var db=api.Open()) {var user=await db.Users.SingleAsync(u=>u.UserId==api.FinanceId);user.Status="Active";await db.SaveChangesAsync();}
        api.Faults.FailReadContaining="B2BSubscriptionId";
        var partial=await api.Finance().GetFromJsonAsync<FinanceDashboardResponse>("api/finance/dashboard?period=Day&date=2026-10-25");
        Assert.Contains("Subscriptions",partial!.Unavailable);Assert.Null(partial.Metrics["Subscriptions"]);
        Assert.Equal(280000m,partial.Metrics["Gmv"]);
        var recovered=await api.Finance().GetFromJsonAsync<FinanceDashboardResponse>("api/finance/dashboard?period=Day&date=2026-10-25");
        Assert.Empty(recovered!.Unavailable);Assert.Equal(0m,recovered.Metrics["Subscriptions"]);
        Assert.Equal(partial.Metrics["Gmv"],recovered.Metrics["Gmv"]);
    }

    [CommerceSqlFact,Trait("UseCase","UC-FIN-02")]
    public async Task PaymentSearch_InvalidFiltersAndUnmatchedReferenceDoNotWrite()
    {
        await using var api=await ApiHost.StartAsync();api.Faults.Writes=0;
        foreach(string query in new[]{"from=2026-10-27&to=2026-10-25","category=Unsupported"}) {
            using var response=await api.Finance().GetAsync("api/finance/payments?"+query);Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        }
        var empty=await api.Finance().GetFromJsonAsync<AgriSustain.Application.Common.PagedResponse<FinancePaymentRow>>(
            "api/finance/payments?search=UNMATCHED-REPORT-REFERENCE");
        Assert.Empty(empty!.Items);Assert.Equal(0,empty.Total);Assert.Equal(0,api.Faults.Writes);
    }

    private static Order Order(ApiHost api,DateTime at,decimal amount,string code)=>new() {
        BuyerUserId=api.OtherBuyerId,OrderCode=code,OrderType="Retail",OrderDate=at,OrderStatus="Completed",
        FinalAmount=amount,TotalAmount=amount,ShippingAddress="Test address",RecipientNameSnapshot="Buyer",
        RecipientPhoneSnapshot="0912345678",CheckoutRequestKey=Guid.NewGuid().ToString("D") };
}
