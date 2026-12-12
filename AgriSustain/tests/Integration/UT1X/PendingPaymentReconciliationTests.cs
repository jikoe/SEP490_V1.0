using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Finance;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed partial class FinanceReconciliationSqlTests
{
    [CommerceSqlFact]
    public async Task GatewayFailure_KeepsPaymentPendingThenFreshRetryAppliesOnce()
    {
        using var gateway=new Statement {FailNext=true};
        await using var fixture=await CommerceDatabase.Create(Settings,gateway);
        long staff=await StaffAsync(fixture);var now=fixture.Clock.GetUtcNow().UtcDateTime;
        var order=new Order {BuyerUserId=fixture.BuyerId,OrderCode="RC-RETRY",OrderType="Retail",OrderStatus="PendingPayment",
            OrderDate=now.AddMinutes(-5),FinalAmount=100000,TotalAmount=100000,PaymentMethod="SePay",ShippingAddress="Test",
            RecipientNameSnapshot="Buyer",RecipientPhoneSnapshot="0900000000",CheckoutRequestKey=Guid.NewGuid().ToString("D"),ReservationExpiresAt=now.AddMinutes(15)};
        FinancePaymentRules.AddSePayRequest(order);await fixture.Edit(db=>{db.Orders.Add(order);return Task.CompletedTask;});
        var payment=Assert.Single(order.PaymentTransactions);gateway.Reference=FinancePaymentRules.OrderReference(order.OrderCode);gateway.PaidAt=now.AddMinutes(-1);
        string url=$"api/finance/payments/{payment.PaymentTransactionId}";var client=fixture.As(staff,"FinanceStaff");
        var before=(await client.GetFromJsonAsync<FinancePaymentDetail>(url))!;
        var failed=await CheckAsync(client,url,new ReconcilePaymentRequest(before.Version,Guid.NewGuid().ToString("D")));
        Assert.Equal("VerificationFailed",failed.Outcome);Assert.Equal("Pending",failed.Detail.Payment.Status);Assert.Equal(100000,failed.Detail.Obligation!.Unpaid);
        await using(var db=fixture.Open())Assert.Equal("PendingPayment",(await db.Orders.SingleAsync(o=>o.OrderId==order.OrderId)).OrderStatus);
        var current=(await client.GetFromJsonAsync<FinancePaymentDetail>(url))!;
        var request=new ReconcilePaymentRequest(current.Version,Guid.NewGuid().ToString("D"));
        var retry=await CheckAsync(client,url,request);Assert.Equal("Succeeded",retry.Outcome);Assert.Equal(0,retry.Detail.Obligation!.Unpaid);
        Assert.Equal("Succeeded",(await CheckAsync(client,url,request)).Outcome);Assert.Equal(2,gateway.Reads);
        await using var saved=fixture.Open();Assert.Equal(1,await saved.PaymentTransactions.CountAsync(p=>p.OrderId==order.OrderId));
        Assert.Equal(1,await saved.AuditLogs.CountAsync(a=>a.EntityId==payment.PaymentTransactionId&&a.Action==FinancePaymentRules.AuditAction&&a.NewValue!.Contains("Succeeded")));
    }
}
