using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Marketplace;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed partial class OfftakeDisputeSqlTests
{
    [CommerceSqlFact,Trait("UseCase","UC-WB-05")]
    public async Task ProposalSaveFailure_RollsBackAllRowsAndSameRequestCanRetry()
    {
        await using var fixture=await CommerceDatabase.Create();await ArrangeShippedContract(fixture);
        await using var before=fixture.Open();
        int contracts=await before.B2bcontracts.CountAsync(),versions=await before.ContractVersions.CountAsync(),
            signatures=await before.ContractSignatures.CountAsync(),milestones=await before.ContractMilestones.CountAsync(),notices=await before.Notifications.CountAsync();
        long farmer=await before.Products.Where(p=>p.ProductId==fixture.ProductId).Select(p=>p.FarmerProfileId).SingleAsync();
        var input=Proposal(fixture,farmer);
        fixture.Failure.Armed=true;
        var client=fixture.As(fixture.BuyerId,"WholesaleBuyer");
        using var failed=await client.PostAsJsonAsync("api/b2b/contracts",input);
        Assert.True(failed.StatusCode==HttpStatusCode.InternalServerError,await failed.Content.ReadAsStringAsync());
        var json=await failed.Content.ReadFromJsonAsync<JsonElement>();Assert.Equal("SERVER_ERROR",json.GetProperty("code").GetString());
        Assert.DoesNotContain("Test-only persistence failure",json.GetRawText());
        await using var saved=fixture.Open();
        Assert.Equal(contracts,await saved.B2bcontracts.CountAsync());Assert.Equal(versions,await saved.ContractVersions.CountAsync());
        Assert.Equal(signatures,await saved.ContractSignatures.CountAsync());Assert.Equal(milestones,await saved.ContractMilestones.CountAsync());
        Assert.Equal(notices,await saved.Notifications.CountAsync());
        using var retry=await client.PostAsJsonAsync("api/b2b/contracts",input);
        Assert.Equal(HttpStatusCode.Created,retry.StatusCode);
        Assert.Equal(contracts+1,await saved.B2bcontracts.CountAsync());Assert.Equal(signatures+1,await saved.ContractSignatures.CountAsync());
        Assert.Equal(notices+2,await saved.Notifications.CountAsync());
    }

    [CommerceSqlFact,Trait("UseCase","UC-WB-07")]
    public async Task ContractDetail_InvoiceMetadataReadOnlyAndTransientReloadRecovers()
    {
        await using var fixture=await CommerceDatabase.Create();var setup=await ArrangeShippedContract(fixture);
        var at=fixture.Clock.GetUtcNow().UtcDateTime;
        await fixture.Edit(db=> {db.Invoices.Add(new Invoice {ContractMilestoneId=setup.MilestoneId,
            InvoiceNumber="OFT-INV-REPORT",IssuedAt=at,DueAt=at.AddDays(7),TotalAmount=250000,InvoiceStatus="Issued"});return Task.CompletedTask;});
        var client=fixture.As(fixture.BuyerId,"WholesaleBuyer");string path=$"api/b2b/contracts/{setup.ContractId}";
        fixture.ReportFaults.Writes=0;
        var detail=await Detail(client,path);var milestone=Assert.Single(detail.Milestones);
        Assert.Equal(setup.MilestoneId,milestone.Id);
        var invoice=Assert.Single(detail.Invoices);
        Assert.Equal("OFT-INV-REPORT",invoice.Number);Assert.Equal(at,invoice.IssuedAt);
        Assert.Equal(at.AddDays(7),invoice.DueAt);Assert.Equal(250000m,invoice.Amount);Assert.Equal("Issued",invoice.Status);
        var snapshot=JsonSerializer.SerializeToElement(invoice,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("OFT-INV-REPORT",snapshot.GetRawText());Assert.Contains("250000",snapshot.GetRawText());
        Assert.Contains("Issued",snapshot.GetRawText());
        Assert.Equal(0,fixture.ReportFaults.Writes);
        fixture.ReportFaults.FailReadContaining="B2BContract";
        using var failed=await client.GetAsync(path);Assert.Equal(HttpStatusCode.InternalServerError,failed.StatusCode);
        var problem=await failed.Content.ReadFromJsonAsync<JsonElement>();Assert.Contains("MSG126",problem.GetProperty("title").GetString());
        var recovered=await Detail(client,path);Assert.Equal(detail.Code,recovered.Code);
        Assert.Equal(snapshot.GetRawText(),JsonSerializer.SerializeToElement(Assert.Single(recovered.Invoices),new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetRawText());
        Assert.Equal(0,fixture.ReportFaults.Writes);
    }

    [CommerceSqlFact,Trait("UseCase","UC-MKT-02")]
    public async Task MarketplaceWholesaleHandoff_PreservesProductAndRequiresApprovedBuyer()
    {
        await using var fixture=await CommerceDatabase.Create();await ArrangeShippedContract(fixture);
        await using var db=fixture.Open();long farmer=await db.Products.Where(p=>p.ProductId==fixture.ProductId).Select(p=>p.FarmerProfileId).SingleAsync();
        int before=await db.B2bcontracts.CountAsync();fixture.ReportFaults.Writes=0;
        var client=fixture.As(fixture.BuyerId,"WholesaleBuyer");
        var detail=(await client.GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{fixture.ProductId}"))!.Data!;
        Assert.Equal(fixture.ProductId,detail.Product.Id);Assert.NotNull(detail.WholesalePrice);
        Assert.Equal(0,fixture.ReportFaults.Writes);Assert.Equal(before,await db.B2bcontracts.CountAsync());
        using var draft=await client.PostAsJsonAsync("api/b2b/contracts/drafts",Proposal(fixture,farmer));
        Assert.True(draft.StatusCode==HttpStatusCode.Created,await draft.Content.ReadAsStringAsync());
        Assert.Equal(before+1,await db.B2bcontracts.CountAsync());
        var input=Proposal(fixture,farmer);
        await fixture.Edit(async data=> {var buyer=await data.WholesaleBuyerProfiles.SingleAsync(b=>b.UserId==fixture.OtherBuyerId);buyer.VerificationStatus="Pending";});
        using var denied=await fixture.As(fixture.OtherBuyerId,"WholesaleBuyer").PostAsJsonAsync("api/b2b/contracts/drafts",input);
        Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);Assert.Equal(before+1,await db.B2bcontracts.CountAsync());
    }

    private static OfftakeProposalRequest Proposal(CommerceDatabase fixture,long farmer)=>new(Guid.NewGuid(),farmer,fixture.ProductId,
        20,25000,new(2026,11,1),new(2026,12,20),new(2026,11,20),
        string.Join("\n\n",new[]{1,2,3,4,6,7,8}.Select(n=>$"Điều {n}: Điều khoản\nNội dung {n}")),"Thanh toán khi nhận");
}
