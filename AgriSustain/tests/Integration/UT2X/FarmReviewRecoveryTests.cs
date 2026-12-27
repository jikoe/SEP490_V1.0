using AgriSustain.Application.DTOs.Complaints;
using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.FarmManagement;
using AgriSustain.UT2X.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.UT2X.Integration;

public sealed class FarmReviewRecoveryTests
{
    [SqlFact, Trait("CaseId","IT-FAR-01-UI-005")]
    public async Task FarmReview_SeasonReadRecovers()
    {
        await using var f = await FarmerDatabase.Create();
        const string url = "api/farmer/crop-seasons";
        var before = await f.Get<PageResult<SeasonResponse>>(url);
        f.ReadFailure.Armed = true;
        await FarmerDatabase.Error(await f.Farmer().GetAsync(url), HttpStatusCode.InternalServerError, FarmManagementMessages.MSG126);
        var after = await f.Get<PageResult<SeasonResponse>>(url);
        Assert.NotEmpty(before.Items);
        Assert.Equal(before.Items.Select(s => s.CropSeasonId), after.Items.Select(s => s.CropSeasonId));
        Assert.Empty((await f.Get<PageResult<SeasonResponse>>(url + "?keyword=NO_MATCH_9462")).Items);
    }

    [SqlFact, Trait("CaseId","IT-FAR-02-UI-005")]
    public async Task FarmReview_LogReadRecoversWithoutNewRecord()
    {
        await using var f = await FarmerDatabase.Create();
        const string url = "api/farmer/farming-logs";
        var log = await f.Post<FarmingLogResponse>(url, f.Log());
        f.ReadFailure.Armed = true;
        await FarmerDatabase.Error(await f.Farmer().GetAsync(url), HttpStatusCode.InternalServerError, FarmManagementMessages.MSG126);
        var after = await f.Get<PageResult<FarmingLogResponse>>(url + "?seasonId=" + f.SeasonId);
        Assert.Equal(log.CultivationLogId, Assert.Single(after.Items).CultivationLogId);
        await using var db = f.Open();
        Assert.Single(await db.CultivationLogs.ToListAsync());
        Assert.Single(await db.AuditLogs.ToListAsync());
    }

    [SqlFact, Trait("CaseId","IT-FAR-01-UI-002")]
    public async Task FarmReview_InvalidSeasonInputs()
    {
        await using var f = await FarmerDatabase.Create();
        const string url = "api/farmer/crop-seasons";
        await using var db = f.Open();
        var count = await db.CropSeasons.CountAsync();
        var input = f.Plan();
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url,
            input with { EstimatedHarvestDate = input.PlantingDate.AddDays(-1) }),
            HttpStatusCode.BadRequest, FarmManagementMessages.MSG92);
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url, f.Plan() with { EstimatedYield = -1 }),
            HttpStatusCode.BadRequest, FarmManagementMessages.MSG93);
        Assert.Equal(count, await db.CropSeasons.CountAsync());
    }

    [SqlFact, Trait("CaseId","IT-FAR-04-UI-006")]
    public async Task FarmReview_InvalidBatchAndRetry()
    {
        await using var f = await FarmerDatabase.Create();
        const string url = "api/farmer/harvest-batches";
        Assert.Empty((await f.Get<PageResult<BatchResponse>>(url + "?keyword=NO_MATCH")).Items);
        f.ReadFailure.Armed = true;
        await FarmerDatabase.Error(await f.Farmer().GetAsync(url), HttpStatusCode.InternalServerError, FarmManagementMessages.MSG126);
        await using var db = f.Open();
        var count = await db.HarvestBatches.CountAsync();
        var input = f.Harvest();
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url+"/harvest",
            input with { ExpirationDate = input.ActualHarvestDate }),
            HttpStatusCode.BadRequest, FarmManagementMessages.MSG102);
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url+"/harvest", f.Harvest() with { Unit="invalid" }),
            HttpStatusCode.BadRequest, FarmManagementMessages.MSG103);
        Assert.Equal(count, await db.HarvestBatches.CountAsync());
    }

    [SqlFact, Trait("CaseId","IT-FAR-10-UI-004")]
    public async Task FarmReview_ComplaintReadRecovers()
    {
        await using var f = await FarmerDatabase.Create();
        const string url = "api/farmer/complaints?keyword=";
        Assert.Empty((await f.Get<FarmerComplaintPage>(url+"NO_MATCH")).Items);
        f.ReadFailure.Armed = true;
        var error = await f.Farmer().GetAsync(url+"TEST-SELLER");
        var body = await error.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SqlException", body);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        await FarmerDatabase.Error(error, HttpStatusCode.InternalServerError, FarmManagementMessages.MSG126);
        Assert.Equal(f.TicketId, Assert.Single((await f.Get<FarmerComplaintPage>(url+"TEST-SELLER")).Items).Id);
    }

    [SqlFact, Trait("CaseId","IT-FAR-10-UI-002")]
    public async Task FarmReview_RejectShortExplanationAndBadFile()
    {
        await using var f=await FarmerDatabase.Create();
        var url=$"api/farmer/complaints/{f.TicketId}";
        var before=await f.Get<FarmerComplaintDetail>(url);
        var input=await f.Response();
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url+"/responses",
            input with { Explanation="         short         " }),HttpStatusCode.BadRequest,FarmerComplaintMessages.Invalid);
        await FarmerDatabase.Error(await f.Farmer().PostAsJsonAsync(url+"/responses",
            (await f.Response()) with { EvidenceUrls=[System.IO.Path.ChangeExtension(f.Evidence,".exe")] }),
            HttpStatusCode.BadRequest,FarmerComplaintMessages.Invalid);
        var after=await f.Get<FarmerComplaintDetail>(url);
        Assert.Equal(before.Version,after.Version);
        Assert.Empty(after.History);
        Assert.True(Assert.Single(after.Requests).CanRespond);
    }
}
