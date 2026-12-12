using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Auth;
using AgriSustain.Application.DTOs.Complaints;
using AgriSustain.Application.Services.Complaints;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

public sealed class PendingFeedbackTests
{
    [CommerceSqlFact,Trait("UseCase","UC-AUTH-06")]
    public async Task PasswordStorageFailure_PreservesOldCredentialAndRetrySucceeds()
    {
        await using var api=await ApiHost.StartAsync();
        await using var db=api.Open();
        string original=await db.Users.Where(u=>u.UserId==api.ResetUserId).Select(u=>u.PasswordHash).SingleAsync();
        api.Faults.FailReadContaining="UPDATE";
        var input=new ChangePasswordRequest(ApiHost.ResetPassword,"FreshPass123","FreshPass123");
        using var failure=await api.As(api.ResetUserId,"RetailCustomer").PostAsJsonAsync("api/auth/change-password",input);
        Assert.Equal(HttpStatusCode.InternalServerError,failure.StatusCode);
        Assert.DoesNotContain("Report test:",await failure.Content.ReadAsStringAsync());
        await using var fresh=api.Open();
        Assert.Equal(original,await fresh.Users.Where(u=>u.UserId==api.ResetUserId).Select(u=>u.PasswordHash).SingleAsync());
        using var oldLogin=await api.Anonymous().PostAsJsonAsync("api/auth/login",new {identifier=ApiHost.ResetEmail,password=ApiHost.ResetPassword});
        Assert.Equal(HttpStatusCode.OK,oldLogin.StatusCode);
        using var retry=await api.As(api.ResetUserId,"RetailCustomer").PostAsJsonAsync("api/auth/change-password",input);
        Assert.Equal(HttpStatusCode.OK,retry.StatusCode);
    }

    [CommerceSqlTheory,Trait("UseCase","UC-RC-05")]
    [InlineData("rating1")][InlineData("rating5")][InlineData("rating0")][InlineData("rating6")]
    [InlineData("blank")][InlineData("overlong")][InlineData("foreign")][InlineData("not-completed")]
    [InlineData("not-received")][InlineData("cancelled-item")][InlineData("duplicate")][InlineData("save-failure")][InlineData("missing-item")]
    public async Task Review_BoundariesEligibilityAndTransactionalRetry(string scenario)
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var order=await db.Orders.Include(o=>o.SellerOrders).ThenInclude(s=>s.OrderItems).SingleAsync();
        order.OrderStatus=scenario=="not-completed"?"Delivered":"Completed";
        var seller=order.SellerOrders.Single(s=>s.SellerOrderId==api.SellerOrderId);
        seller.Status="Completed";seller.ReceivedAt=scenario=="not-received"?null:api.Clock.Now.UtcDateTime;
        var item=seller.OrderItems.Single(i=>i.OrderItemId==api.SpinachItemId);
        if(scenario=="cancelled-item")item.ItemStatus="Cancelled";
        if(scenario=="duplicate")db.ProductReviews.Add(new ProductReview {OrderItemId=item.OrderItemId,
            UserId=api.OtherBuyerId,RatingStars=4,Comment="Original",IsPurchasedVerified=true,
            ModerationStatus="Approved",ReviewDate=api.Clock.Now.UtcDateTime});
        await db.SaveChangesAsync();
        int rating=scenario=="rating1"?1:scenario=="rating0"?0:scenario=="rating6"?6:5;
        string comment=scenario=="blank"?" ":new string('x',scenario=="overlong"?1001:1000);
        using var owner=api.NewClient(api.OtherBuyerId,"RetailCustomer");
        string path=$"api/orders/{order.OrderId}/reviews/{(scenario=="missing-item"?long.MaxValue:item.OrderItemId)}";
        if(scenario=="save-failure")api.Faults.FailAfterSave=true;
        using var form=ReviewForm(rating,comment);
        using var response=await (scenario=="foreign"?api.Buyer():owner).PostAsync(path,form);
        var expected=scenario switch {
            "rating0" or "rating6" or "blank" or "overlong"=>HttpStatusCode.BadRequest,
            "foreign" or "not-completed" or "not-received" or "cancelled-item" or "duplicate" or "missing-item"=>HttpStatusCode.Conflict,
            "save-failure"=>HttpStatusCode.InternalServerError,_=>HttpStatusCode.OK};
        Assert.Equal(expected,response.StatusCode);
        await using var saved=api.Open();
        var reviews=await saved.ProductReviews.AsNoTracking().ToArrayAsync();
        if(scenario is "rating1" or "rating5") {var review=Assert.Single(reviews);Assert.Equal(rating,review.RatingStars);Assert.Equal(comment,review.Comment);}
        else if(scenario=="duplicate")Assert.Equal("Original",Assert.Single(reviews).Comment);
        else Assert.Empty(reviews);
        if(scenario=="save-failure") {
            using var retryForm=ReviewForm(5,comment);using var retry=await owner.PostAsync(path,retryForm);
            Assert.Equal(HttpStatusCode.OK,retry.StatusCode);Assert.Equal(1,await saved.ProductReviews.CountAsync());
        }
    }

    [CommerceSqlTheory,Trait("UseCase","UC-RC-06")]
    [InlineData("duplicate")][InlineData("foreign")][InlineData("missing-item")]
    [InlineData("no-files")][InlineData("no-video")][InlineData("two-videos")]
    [InlineData("too-many-images")][InlineData("bad-signature")][InlineData("oversize-image")]
    [InlineData("save-failure")]
    public async Task Complaint_RejectsInvalidEvidenceAndRollsBackFailedSubmission(string scenario)
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var ticket=await db.DisputeTickets.SingleAsync();ticket.TicketStatus=DisputeTicket.StatusRejected;
        var order=await db.Orders.SingleAsync();await db.SaveChangesAsync();
        using var owner=api.NewClient(api.OtherBuyerId,"RetailCustomer");
        string path=$"api/orders/{order.OrderId}/complaints";
        if(scenario=="duplicate") {
            using var first=ComplaintForm(api.SpinachItemId,"valid");using var created=await owner.PostAsync(path,first);
            Assert.Equal(HttpStatusCode.OK,created.StatusCode);
        }
        int beforeTickets=await db.DisputeTickets.CountAsync(),beforeEvidence=await db.DisputeEvidences.CountAsync();
        int beforeNotices=await db.Notifications.CountAsync();
        int beforeFiles=api.EvidenceFileCount;
        if(scenario=="save-failure")api.Faults.FailAfterSave=true;
        using var form=ComplaintForm(scenario=="missing-item"?long.MaxValue:api.SpinachItemId,scenario);
        using var response=await (scenario=="foreign"?api.Buyer():owner).PostAsync(path,form);
        var expected=scenario switch {"save-failure"=>HttpStatusCode.InternalServerError,
            "duplicate" or "foreign" or "missing-item"=>HttpStatusCode.Conflict,_=>HttpStatusCode.BadRequest};
        Assert.Equal(expected,response.StatusCode);
        await using var saved=api.Open();Assert.Equal(beforeTickets,await saved.DisputeTickets.CountAsync());
        Assert.Equal(beforeEvidence,await saved.DisputeEvidences.CountAsync());Assert.Equal(beforeNotices,await saved.Notifications.CountAsync());
        Assert.Equal(beforeFiles,api.EvidenceFileCount);
        if(scenario=="save-failure") {
            using var retryForm=ComplaintForm(api.SpinachItemId,"valid");using var retry=await owner.PostAsync(path,retryForm);
            Assert.Equal(HttpStatusCode.OK,retry.StatusCode);Assert.Equal(beforeTickets+1,await saved.DisputeTickets.CountAsync());
            Assert.Equal(beforeEvidence+2,await saved.DisputeEvidences.CountAsync());
            Assert.Equal(beforeFiles+2,api.EvidenceFileCount);
        }
    }

    [CommerceSqlTheory,Trait("UseCase","UC-RC-07")]
    [InlineData("list-scope")][InlineData("another-request")][InlineData("foreign")][InlineData("farmer-request")]
    [InlineData("expired")][InlineData("answered")][InlineData("closed")][InlineData("short")]
    [InlineData("long")][InlineData("no-files")][InlineData("six-files")][InlineData("two-videos")]
    [InlineData("foreign-file")][InlineData("save-failure")]
    public async Task ComplaintResponse_AccessValidationRemainingRequestsAndRollback(string scenario)
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var ticket=await db.DisputeTickets.Include(t=>t.DisputeEvidenceRequests).SingleAsync();
        var request=ticket.RequestInformation(api.OtherBuyerId,"Provide supporting receipt.",api.SupportId,
            api.Clock.Now.UtcDateTime,TimeSpan.FromHours(48));
        if(scenario=="farmer-request")request.RequestedPartyUserId=api.FarmerUserId;
        // DueAt is a SQL computed column (RequestedAt + 48 hours).
        if(scenario=="expired")request.RequestedAt=api.Clock.Now.UtcDateTime.AddHours(-49);
        if(scenario=="answered")request.MarkAnswered(api.Clock.Now.UtcDateTime);
        if(scenario=="closed")ticket.TicketStatus=DisputeTicket.StatusClosed;
        if(scenario=="another-request")ticket.RequestInformation(api.FarmerUserId,"Farmer must answer too.",api.SupportId,
            api.Clock.Now.UtcDateTime,TimeSpan.FromHours(48));
        await db.SaveChangesAsync();
        using var owner=api.NewClient(api.OtherBuyerId,"RetailCustomer");
        string path=$"api/customer/complaints/{ticket.DisputeTicketId}";
        if(scenario=="list-scope") {
            var mine=await owner.GetFromJsonAsync<Result<PagedResponse<CustomerComplaintListItem>>>("api/customer/complaints");
            var other=await api.Buyer().GetFromJsonAsync<Result<PagedResponse<CustomerComplaintListItem>>>("api/customer/complaints");
            Assert.Equal(ticket.DisputeTicketId,Assert.Single(mine!.Data!.Items).Id);Assert.Empty(other!.Data!.Items);
            using var forbidden=await api.Buyer().GetAsync(path);Assert.False(forbidden.IsSuccessStatusCode);return;
        }
        var detail=(await owner.GetFromJsonAsync<Result<CustomerComplaintDetail>>(path))!.Data!;
        string url=await Upload(owner,"receipt.pdf","%PDF-1.7\n"u8.ToArray());
        var input=new CustomerComplaintResponseRequest(request.EvidenceRequestId,
            new string('x',scenario=="short"?14:scenario=="long"?2001:30),[url],Guid.NewGuid().ToString("D"),detail.Version);
        input=scenario switch {
            "no-files"=>input with {EvidenceUrls=[]},
            "six-files"=>input with {EvidenceUrls=Enumerable.Range(0,6).Select(i=>$"/test/{i}.pdf").ToArray()},
            "two-videos"=>input with {EvidenceUrls=["/test/one.mp4","/test/two.mp4"]},
            "foreign-file"=>input with {EvidenceUrls=["/api/files/evidence/999/foreign.pdf"]},_=>input};
        int beforeNotices=await db.Notifications.CountAsync();
        if(scenario=="save-failure")api.Faults.FailAfterSave=true;
        using var response=await (scenario=="foreign"?api.Buyer():owner).PostAsJsonAsync(path+"/responses",input);
        var expected=scenario switch {"another-request"=>HttpStatusCode.OK,
            "foreign" or "farmer-request"=>HttpStatusCode.Forbidden,
            "expired" or "answered" or "closed"=>HttpStatusCode.Conflict,
            "save-failure"=>HttpStatusCode.InternalServerError,_=>HttpStatusCode.BadRequest};
        Assert.Equal(expected,response.StatusCode);
        await using var saved=api.Open();
        if(scenario=="another-request") {
            var after=await saved.DisputeTickets.Include(t=>t.DisputeEvidenceRequests).SingleAsync();
            Assert.Equal(DisputeTicket.StatusWaitingInfo,after.TicketStatus);
            Assert.Equal(1,after.DisputeEvidenceRequests.Count(r=>r.RequestStatus==DisputeTicket.EvidenceRequestPending));
            Assert.Single(await saved.DisputeEvidences.ToArrayAsync());return;
        }
        Assert.Empty(await saved.DisputeEvidences.ToArrayAsync());
        Assert.False(await saved.AuditLogs.AnyAsync(a=>a.Action==CustomerComplaintService.ResponseAction));
        Assert.Equal(beforeNotices,await saved.Notifications.CountAsync());
        if(scenario=="save-failure") {
            var unchanged=await saved.DisputeEvidenceRequests.SingleAsync();Assert.Null(unchanged.RespondedAt);
            using var retry=await owner.PostAsJsonAsync(path+"/responses",input);Assert.Equal(HttpStatusCode.OK,retry.StatusCode);
            Assert.Equal(1,await saved.AuditLogs.CountAsync(a=>a.Action==CustomerComplaintService.ResponseAction));
        }
    }

    private static FormUrlEncodedContent ReviewForm(int rating,string comment)=>new(new Dictionary<string,string>{{"Rating",rating.ToString()},{"Comment",comment}});
    private static MultipartFormDataContent ComplaintForm(long item,string scenario) {
        var form=new MultipartFormDataContent();form.Add(new StringContent(item.ToString()),"OrderItemIds");
        form.Add(new StringContent("Damaged"),"Reason");form.Add(new StringContent("Produce arrived damaged."),"Description");
        if(scenario=="no-files")return form;
        byte[] image=scenario=="bad-signature"?"not an image"u8.ToArray():[255,216,255,217];
        if(scenario=="oversize-image") {image=new byte[5*1024*1024+1];image[0]=255;image[1]=216;image[2]=255;}
        for(int i=0;i<(scenario=="too-many-images"?6:1);i++)form.Add(new ByteArrayContent(image),"Files",$"parcel{i}.jpg");
        if(scenario!="no-video")for(int i=0;i<(scenario=="two-videos"?2:1);i++)
            form.Add(new ByteArrayContent(Convert.FromHexString("000000146674797069736F6D000000006D703432000000086D646174")),"Files",$"video{i}.mp4");
        return form;
    }
    private static async Task<string> Upload(HttpClient owner,string name,byte[] bytes) {
        using var form=new MultipartFormDataContent();form.Add(new ByteArrayContent(bytes),"file",name);
        using var response=await owner.PostAsync("api/customer/complaints/evidence",form);
        var json=await ApiAssert.Status(response,HttpStatusCode.OK);return json.GetProperty("fileUrl").GetString()!;
    }
}
