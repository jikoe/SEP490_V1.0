using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Payouts;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.BackgroundWorkers;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

public sealed partial class FarmerRevenuePayoutIntegrationTests
{
    private sealed class NoSource(bool lookupOnly) : IPayoutGateway
    {
        public PayoutTransferPlan? CreateQr(FarmerPayout p) => lookupOnly ? new SimulatedOutflow().CreateQr(p) : null;
        public bool AuthenticateWebhook(string authorization, string alternateKey) => false;
        public Task<PayoutGatewayLookup> GetTransferStatusAsync(PayoutTransferPlan p, CancellationToken ct)
            => Task.FromResult(new PayoutGatewayLookup([], false, "Offline"));
    }

    private static JsonElement Payload(object? value) =>
        JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [CommerceSqlTheory]
    [InlineData("empty")]
    [InlineData("stale")]
    [InlineData("missing")]
    [InlineData("unverified")]
    [InlineData("held")]
    public async Task FarmReview_InvalidSourceCannotReserve(string condition)
    {
        await using var f = await CommerceDatabase.Create();
        var (_, source) = await Seed(f);
        await using var db = f.Open();
        var repo = new FinanceFarmerPayoutRepository(db);
        var access = new FarmerRevenueRepository(db, Config());
        var farmer = new FarmerPaymentRequestService(repo, access, new(Config()), new(repo, access, Config()));
        var input = new CreateFarmerPayoutRequest { SelectedSourceIds = [source], RequestKey = Guid.NewGuid().ToString() };
        var preview = (await farmer.PreviewAsync(f.FarmerId,input,default)).Value!;
        Assert.True(preview.CanCreate);
        Assert.Equal(preview.Gross - preview.Commission - preview.Deduction, preview.Net);
        Assert.True(preview.Net > 0);
        input.ExpectedBalance = preview.ExpectedBalance;
        await using (var edit = f.Open())
        {
            var bank = await edit.UserBankAccounts.SingleAsync(x => x.UserId == f.FarmerId);
            switch (condition)
            {
                case "empty": input.SelectedSourceIds.Clear(); break;
                case "stale": input.ExpectedBalance = new string('0',64); break;
                case "missing": edit.UserBankAccounts.Remove(bank); break;
                case "unverified": bank.VerificationStatus = "Pending"; break;
                case "held": bank.PayoutHoldUntil = DateTime.UtcNow.AddHours(1); break;
            }
            await edit.SaveChangesAsync();
        }
        var result = await farmer.SubmitAsync(f.FarmerId,input,default);
        Assert.Equal(condition switch { "empty" => "MSG02", "stale" => "CONFLICT", _ => "MSG172" }, result.Error?.Code);
        await using var check = f.Open();
        Assert.False(await check.FarmerPayouts.AnyAsync());
        Assert.False(await check.PayoutItems.AnyAsync());
        Assert.False(await check.Notifications.AnyAsync(n=>n.RelatedRecordType=="FarmerPayout"));
    }

    [CommerceSqlTheory]
    [InlineData("filters")]
    [InlineData("permissions")]
    [InlineData("source")]
    [InlineData("lookup")]
    [InlineData("stale")]
    [InlineData("bank")]
    [InlineData("qr")]
    [InlineData("reconcile")]
    [InlineData("rollback")]
    [InlineData("submit-mail")]
    [InlineData("reject-mail")]
    [InlineData("paid-mail")]
    public async Task FarmReview_FinanceLifecycle(string scenario)
    {
        await using var f = await CommerceDatabase.Create();
        var (actor,source) = await Seed(f);
        await using var db = f.Open();
        var repo = new FinanceFarmerPayoutRepository(db);
        var access = new FarmerRevenueRepository(db, Config());
        var rules = new FarmerPayoutRules(Config());
        var notices = new PayoutNotificationService(repo, access, Config());
        var farmer = new FarmerPaymentRequestService(repo,access,rules,notices);
        var gateway = new SimulatedOutflow();
        var finance = new FinanceFarmerPayoutService(repo,rules,scenario is "source" or "lookup" ? new NoSource(scenario=="lookup") : gateway,notices);
        var input = new CreateFarmerPayoutRequest { SelectedSourceIds=[source], RequestKey=Guid.NewGuid().ToString() };
        var preview = (await farmer.PreviewAsync(f.FarmerId,input,default)).Value!;
        input.ExpectedBalance = preview.ExpectedBalance;
        var id = (await farmer.SubmitAsync(f.FarmerId,input,default)).Value!.Id;
        var profile = (await repo.FarmerForPayoutAsync(id,default))!.Value;
        var ctx = (await repo.LoadContextAsync(profile,id,false,default))!;
        var version = rules.Version(ctx);
        var code = ctx.Payout!.PayoutCode;
        var process = new ProcessFarmerPayoutRequest { RequestKey=Guid.NewGuid().ToString(), ConfirmedNetAmount=preview.Net, ExpectedVersion=version };
        var reject = new RejectFarmerPayoutRequest { RequestKey=Guid.NewGuid().ToString(), Reason="Check recipient", ExpectedVersion=version };
        var check = new ReconcileFarmerPayoutRequest { ExistingOperationKey=code };
        async Task Verify(string status,int opens)
        {
            await using var read = f.Open();
            var payout = await read.FarmerPayouts.Include(p=>p.PayoutItems).SingleAsync();
            Assert.Equal(status,payout.PayoutStatus);
            Assert.Equal(code,payout.PayoutCode);
            Assert.Equal(preview.Net,payout.NetAmount);
            var line = Assert.Single(payout.PayoutItems);
            Assert.Equal(status=="Processed" ? line.GrossAmount : 0m,line.SourceAmountSettled);
            Assert.Equal(opens,await read.AuditLogs.CountAsync(a=>a.EntityId==id && a.EntityType=="FinanceFarmerPayout" && a.Action=="OpenQr"));
            if(status!="Processed") Assert.Null(payout.BankTransferRef);
        }
        Assert.Equal("Pending",Payload((await farmer.DetailAsync(f.FarmerId,id,default)).Value).GetProperty("status").GetString());
        if (scenario=="filters")
        {
            var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            var query=new FarmerPayoutQuery { FarmerId=profile, Keyword=code, Status="Pending", From=today, To=today };
            async Task<int> Total() => Payload((await finance.GetPayoutsAsync(actor,query,default)).Value).GetProperty("total").GetInt32();
            Assert.Equal(1,await Total());
            query.Status="Rejected"; Assert.Equal(0,await Total());
            query.Status="Pending"; query.Keyword="absent-"+code; Assert.Equal(0,await Total());
            query.Keyword=code; query.FarmerId=profile+1; Assert.Equal(0,await Total());
            query.FarmerId=profile; query.To=query.From=today.AddDays(-1); Assert.Equal(0,await Total());
            await Verify("Pending",0); return;
        }
        if(scenario=="permissions")
        {
            long other=f.FarmerId;
            Assert.Equal("FORBIDDEN",(await finance.GetPayoutsAsync(other,new(),default)).Error?.Code);
            Assert.Equal("FORBIDDEN",(await finance.GetContextAsync(other,id,default)).Error?.Code);
            Assert.Equal("FORBIDDEN",(await finance.GetPaymentQrPreviewAsync(other,id,default)).Error?.Code);
            Assert.Equal("FORBIDDEN",(await finance.ProcessPayoutAsync(other,id,process,default)).Error?.Code);
            Assert.Equal("FORBIDDEN",(await finance.RejectRequestAsync(other,id,reject,default)).Error?.Code);
            Assert.Equal("FORBIDDEN",(await finance.ReconcilePayoutAsync(other,id,check,default)).Error?.Code);
            await Verify("Pending",0); return;
        }
        if(scenario is "source" or "lookup")
        {
            Assert.Equal("SOURCE_CONFIG",(await finance.GetPaymentQrPreviewAsync(actor,id,default)).Error?.Code);
            Assert.Equal("SOURCE_CONFIG",(await finance.ProcessPayoutAsync(actor,id,process,default)).Error?.Code);
            await Verify("Pending",0); return;
        }
        if(scenario=="stale")
        {
            process.ConfirmedNetAmount++;
            Assert.Equal("CONFLICT",(await finance.ProcessPayoutAsync(actor,id,process,default)).Error?.Code);
            process.ConfirmedNetAmount=preview.Net;
            process.ExpectedVersion=new string('0',64);
            Assert.Equal("CONFLICT",(await finance.ProcessPayoutAsync(actor,id,process,default)).Error?.Code);
            input.RequestKey=Guid.NewGuid().ToString();
            Assert.False((await farmer.SubmitAsync(f.FarmerId,input,default)).IsSuccess);
            await Verify("Pending",0); return;
        }
        if(scenario=="bank")
        {
            await f.Edit(async edit => (await edit.UserBankAccounts.SingleAsync(x=>x.UserId==f.FarmerId)).AccountNumber="9876543210");
            // Account changes were committed by a different request. Preview starts a new HTTP scope.
            await using var previewDb=f.Open();
            var previewRepo=new FinanceFarmerPayoutRepository(previewDb);
            var previewService=new FinanceFarmerPayoutService(previewRepo,rules,gateway,
                new(previewRepo,new FarmerRevenueRepository(previewDb,Config()),Config()));
            Assert.Equal("ACCOUNT_CHANGED",(await previewService.GetPaymentQrPreviewAsync(actor,id,default)).Error?.Code);
            Assert.False((await finance.ProcessPayoutAsync(actor,id,process,default)).IsSuccess);
            await using var read=f.Open();
            Assert.Equal("0123456789",(await read.FarmerPayouts.SingleAsync()).RecipientAccountNumber);
            await Verify("Pending",0); return;
        }
        if(scenario=="submit-mail")
        {
            await VerifyRetry(f,id,actor);
            await Verify("Pending",0);
            Assert.False((await farmer.PreviewAsync(f.FarmerId,input,default)).Value?.CanCreate==true);
            return;
        }
        if(scenario=="reject-mail")
        {
            Assert.Equal("Rejected",(await finance.RejectRequestAsync(actor,id,reject,default)).Value?.Status);
            await VerifyRetry(f,id,f.FarmerId);
            await Verify("Rejected",0);
            Assert.Equal(reject.Reason,Payload((await farmer.DetailAsync(f.FarmerId,id,default)).Value).GetProperty("rejectionReason").GetString());
            Assert.True((await farmer.PreviewAsync(f.FarmerId,input,default)).Value!.CanCreate);
            return;
        }
        Assert.True((await finance.GetPaymentQrPreviewAsync(actor,id,default)).IsSuccess);
        await Verify("Pending",0);
        Assert.Equal("Processing",(await finance.ProcessPayoutAsync(actor,id,process,default)).Value?.Status);
        await Verify("Processing",1);
        if(scenario=="qr")
        {
            Assert.Equal("Processing",(await finance.ProcessPayoutAsync(actor,id,process,default)).Value?.Status);
            Assert.Equal("CONFLICT",(await finance.RejectRequestAsync(actor,id,reject,default)).Error?.Code);
            var plan=Payload((await finance.GetContextAsync(actor,id,default)).Value).GetProperty("plan");
            Assert.Equal(code,plan.GetProperty("operationKey").GetString());
            Assert.Equal(preview.Net,plan.GetProperty("amount").GetDecimal());
            var recipient=plan.GetProperty("recipientAccountNumber").GetString();
            Assert.EndsWith("6789",recipient);
            Assert.NotEqual("0123456789",recipient);
            Assert.Equal(ctx.Payout.RecipientBankCode,plan.GetProperty("recipientBankCode").GetString());
            await Verify("Processing",1); return;
        }
        if(scenario=="reconcile")
        {
            var none=await finance.ReconcilePayoutAsync(actor,id,check,default);
            Assert.Equal(FinancePayoutMessages.Text("MSG175"),none.Value?.Message);
            Assert.Equal("Processing",(await finance.ReconcileSystemAsync(id,default)).Value?.Status);
            await Verify("Processing",1); return;
        }
        var transfer=new PayoutOutgoingTransfer("review-debit","MB","333333333",preview.Net,DateTime.UtcNow,code,"reference-42","test");
        gateway.Transfers=[transfer];
        if(scenario=="rollback")
        {
            f.Failure.Armed=true;
            await Assert.ThrowsAsync<IOException>(()=>finance.ReconcilePayoutAsync(actor,id,check,default));
            await Verify("Processing",1);
        }
        await using var retryDb=f.Open();
        var fresh=new FinanceFarmerPayoutRepository(retryDb);
        var retry=new FinanceFarmerPayoutService(fresh,rules,gateway,new(fresh,new FarmerRevenueRepository(retryDb,Config()),Config()));
        Assert.Equal("Processed",(await retry.ReconcilePayoutAsync(actor,id,check,default)).Value?.Status);
        if(scenario=="paid-mail") await VerifyRetry(f,id,f.FarmerId);
        Assert.Equal("Processed",(await retry.ReconcilePayoutAsync(actor,id,check,default)).Value?.Status);
        await Verify("Processed",1);
        Assert.Equal(1,await retryDb.AuditLogs.CountAsync(a=>a.EntityType=="FinanceFarmerPayout" && a.EntityId==id && a.Action=="Settled"));
        // Read the committed settlement from a new farmer request, not the original tracked payout.
        await using var detailDb=f.Open();
        var detailRepo=new FinanceFarmerPayoutRepository(detailDb);
        var detailAccess=new FarmerRevenueRepository(detailDb,Config());
        var reader=new FarmerPaymentRequestService(detailRepo,detailAccess,rules,new(detailRepo,detailAccess,Config()));
        var detail=Payload((await reader.DetailAsync(f.FarmerId,id,default)).Value);
        Assert.Equal("Processed",detail.GetProperty("status").GetString());
        Assert.Equal("reference-42",detail.GetProperty("bankTransferRef").GetString());
    }

    private sealed class Mail(long target) : INotificationGateway
    {
        public int Attempts;
        public Task SendEmailAsync(string recipient,string subject,string content,string eventKey,CancellationToken ct)
        {
            if (eventKey=="farmer-payout-email:"+target && ++Attempts==1) throw new IOException("Test email failure");
            return Task.CompletedTask;
        }
    }

    private static async Task VerifyRetry(CommerceDatabase f,long id,long user)
    {
        await using var db=f.Open();
        var rows=db.Notifications.Where(n=>n.RelatedRecordType=="FarmerPayout" && n.RelatedRecordId==id && n.UserId==user);
        long target=(await rows.AsNoTracking().SingleAsync(n=>n.DeliveryChannel=="Email")).NotificationId;
        var mail=new Mail(target);
        await using var services=new ServiceCollection().AddScoped(_=>f.Open()).AddSingleton<INotificationGateway>(mail).BuildServiceProvider();
        using var worker=new FarmerPayoutNotificationWorker(services.GetRequiredService<IServiceScopeFactory>(),NullLogger<FarmerPayoutNotificationWorker>.Instance);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        await worker.StartAsync(timeout.Token);
        try
        {
            async Task Wait(string status)
            {
                while(!await rows.AsNoTracking().AnyAsync(n=>n.NotificationId==target && n.DeliveryStatus==status,timeout.Token))
                    await Task.Delay(100,timeout.Token);
            }
            await Wait("Failed");
            await rows.Where(n=>n.NotificationId==target).ExecuteUpdateAsync(s=>s.SetProperty(n=>n.SentAt,DateTime.UtcNow.AddMinutes(-3)));
            await Wait("Sent");
            Assert.Equal(2,mail.Attempts);
            Assert.Equal(2,await rows.CountAsync());
            Assert.Single(await rows.Where(n=>n.DeliveryChannel=="InApp" && n.DeliveryStatus=="Sent").ToListAsync());
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
