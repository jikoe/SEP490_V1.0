using AgriSustain.Application.DTOs.Payouts;
using AgriSustain.Application.Services;
using AgriSustain.Infrastructure.Repositories;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT3X;

public sealed partial class FarmerRevenuePayoutIntegrationTests
{
    [CommerceSqlFact, Trait("UseCase","UC-FIN-04")]
    public async Task FarmReview_RejectionBoundariesAndReplay()
    {
        await using var f = await CommerceDatabase.Create();
        var (actor, source) = await Seed(f);
        await using var db = f.Open();
        var rules = new FarmerPayoutRules(Config());
        var repo = new FinanceFarmerPayoutRepository(db);
        var access = new FarmerRevenueRepository(db, Config());
        var notices = new PayoutNotificationService(repo, access, Config());
        var farmer = new FarmerPaymentRequestService(repo, access, rules, notices);
        var finance = new FinanceFarmerPayoutService(repo, rules, new SimulatedOutflow(), notices);
        var input = new CreateFarmerPayoutRequest { SelectedSourceIds = [source], RequestKey = Guid.NewGuid().ToString() };
        var preview = await farmer.PreviewAsync(f.FarmerId, input, default);
        Assert.True(preview.Value!.CanCreate);
        input.ExpectedBalance = preview.Value.ExpectedBalance;
        var id = (await farmer.SubmitAsync(f.FarmerId, input, default)).Value!.Id;
        var profile = (await repo.FarmerForPayoutAsync(id, default))!.Value;
        var version = rules.Version((await repo.LoadContextAsync(profile, id, false, default))!);
        RejectFarmerPayoutRequest Request(string text) => new()
        {
            Reason = text, ExpectedVersion = version, RequestKey = Guid.NewGuid().ToString()
        };
        Assert.Equal("FORBIDDEN", (await finance.RejectRequestAsync(f.FarmerId,id,Request("test"),default)).Error?.Code);
        foreach (var (text, code) in new[] { ("  ", "MSG02"), (new string('a',501), "MSG120") })
        {
            Assert.Equal(code, (await finance.RejectRequestAsync(actor,id,Request(text),default)).Error?.Code);
            await using var check = f.Open();
            Assert.Equal("Pending", (await check.FarmerPayouts.SingleAsync()).PayoutStatus);
            Assert.False(await check.Notifications.AnyAsync(n => n.RelatedRecordType == "FarmerPayout" &&
                n.RelatedRecordId == id && n.UserId == f.FarmerId));
            Assert.NotEqual(true,(await farmer.PreviewAsync(f.FarmerId,input,default)).Value?.CanCreate);
        }
        var valid = Request(new string('b',500));
        for (int i=0; i<2; i++)
            Assert.Equal("Rejected",(await finance.RejectRequestAsync(actor,id,valid,default)).Value?.Status);
        Assert.True((await farmer.PreviewAsync(f.FarmerId,input,default)).Value!.CanCreate);
        await using var verify = f.Open();
        Assert.Equal(1, await verify.AuditLogs.CountAsync(a => a.EntityType == "FinanceFarmerPayout" &&
            a.EntityId == id && a.Action == "Rejected"));
        var channels = await verify.Notifications.Where(n => n.RelatedRecordType == "FarmerPayout" &&
            n.RelatedRecordId == id && n.UserId == f.FarmerId).Select(n => n.DeliveryChannel).ToListAsync();
        Assert.Equal(2,channels.Count);
        Assert.Equal(2,channels.Distinct().Count());
    }
}
