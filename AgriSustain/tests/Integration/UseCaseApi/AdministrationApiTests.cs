using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Administration;
using AgriSustain.Application.DTOs.Products;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

/// <summary>UC-ADM-03 and UC-ADM-05 through UsersController / CategoriesController on SQL Server.</summary>
[Trait("Layer", "SqlIntegration")]
public sealed class AdministrationApiTests : IAsyncLifetime
{
    private ApiHost _api = null!;

    public async Task InitializeAsync() => _api = await ApiHost.StartAsync();

    public async Task DisposeAsync() => await _api.DisposeAsync();

    // ---------- UC-ADM-03 ----------

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 #09] Anonymous request to the user list is challenged")]
    public async Task Users_Anonymous_Unauthorized()
    {
        var response = await _api.Anonymous().GetAsync("api/users");

        await ApiAssert.Status(response, HttpStatusCode.Unauthorized);
        Assert.DoesNotContain("@example.test", await response.Content.ReadAsStringAsync());
        // The request is challenged before the controller: AdministrationService is never called.
        Assert.DoesNotContain(_api.AdministrationCalls, call => call.StartsWith("Service."));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 #10] Retail customer cannot open the user list")]
    public async Task Users_RetailCustomer_Forbidden()
    {
        var response = await _api.Buyer().GetAsync("api/users");

        await ApiAssert.Status(response, HttpStatusCode.Forbidden);
        Assert.DoesNotContain("@example.test", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(_api.AdministrationCalls, call => call.StartsWith("Service."));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 #11] Page size above 100 is rejected")]
    public async Task Users_PageSize101_Validation()
    {
        await ApiAssert.Problem(await _api.Admin().GetAsync("api/users?page=1&pageSize=101"),
            HttpStatusCode.BadRequest, "VALIDATION");

        // The service ran its checks and stopped: the user search query was never sent.
        Assert.Contains("Service.SearchUsersAsync", _api.AdministrationCalls);
        Assert.DoesNotContain("Repository.SearchUsersAsync", _api.AdministrationCalls);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 #12] Suspend without a reason returns a field error and changes nothing")]
    public async Task Users_SuspendBlankReason_FieldError()
    {
        var response = await _api.Admin().PostAsJsonAsync($"api/users/{_api.BuyerId}/status-actions",
            new AccountActionRequest("suspend", "", true, "Active"));

        var problem = await ApiAssert.Status(response, HttpStatusCode.BadRequest);
        ApiAssert.HasFieldError(problem, "Reason");
        await using var db = _api.Open();
        Assert.Equal("Active", (await db.Users.SingleAsync(user => user.UserId == _api.BuyerId)).Status);
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 #13] A stale second suspend is a state conflict")]
    public async Task Users_StaleSecondSuspend_Conflict()
    {
        string url = $"api/users/{_api.BuyerId}/status-actions";
        var first = await _api.Admin().PostAsJsonAsync(url, new AccountActionRequest("suspend", "Vi phạm", true, "Active"));
        var second = await _api.Admin().PostAsJsonAsync(url, new AccountActionRequest("suspend", "Vi phạm", true, "Active"));

        var accepted = await ApiAssert.Status(first, HttpStatusCode.OK);
        Assert.Equal("Suspended", accepted.GetProperty("account").GetProperty("status").GetString());
        var conflict = await ApiAssert.Problem(second, HttpStatusCode.Conflict, "STATE_CONFLICT");
        // MSG-UM-06 (Report 3): "This account has changed or this action has already been processed. Refresh its
        // current status before confirming again. No additional change was made."
        string title = conflict.GetProperty("title").GetString()!;
        Assert.StartsWith("Tài khoản này đã thay đổi hoặc thao tác đã được xử lý. Hãy tải lại trạng thái hiện tại trước khi xác nhận lại.", title);
        Assert.Contains("Không có thay đổi nào khác được thực hiện.", title);
        await using var db = _api.Open();
        Assert.Equal("Suspended", (await db.Users.SingleAsync(user => user.UserId == _api.BuyerId)).Status);
        Assert.Single(await db.AuditLogs.Where(log => log.EntityType == "User").ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM03-14] Suspending a retail customer: status, audit, email with reason, sessions revoked, sign-in refused")]
    public async Task Users_SuspendRetailCustomer_EndToEnd()
    {
        const string password = "Buyer123";
        await using (var db = _api.Open())
        {
            var buyer = await db.Users.SingleAsync(user => user.UserId == _api.BuyerId);
            var passwords = _api.Service(sp => sp.GetRequiredService<IPasswordService>(), out var scope);
            using (scope) buyer.PasswordHash = passwords.Hash(buyer, password);
            db.RefreshTokens.Add(new RefreshToken { UserId = _api.BuyerId, TokenHash = "adm03-14",
                ExpiresAt = ApiHost.T0.AddDays(7), CreatedAt = ApiHost.T0 });
            await db.SaveChangesAsync();
        }
        object login = new { identifier = "buyer@example.test", password };
        await ApiAssert.Status(await _api.Anonymous().PostAsJsonAsync("api/auth/login", login), HttpStatusCode.OK);

        var list = await ApiAssert.Status(await _api.Admin().GetAsync("api/users?role=RetailCustomer"), HttpStatusCode.OK);
        var row = list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetInt64() == _api.BuyerId);
        Assert.True(row.GetProperty("canSuspend").GetBoolean());
        Assert.All(list.GetProperty("items").EnumerateArray(),
            item => Assert.Equal("RetailCustomer", item.GetProperty("role").GetString()));

        var response = await _api.Admin().PostAsJsonAsync($"api/users/{_api.BuyerId}/status-actions",
            new AccountActionRequest("suspend", "Vi phạm chính sách", true, "Active"));

        var result = await ApiAssert.Status(response, HttpStatusCode.OK);
        Assert.Equal($"Tài khoản #{_api.BuyerId} đã được tạm ngưng.", result.GetProperty("message").GetString()); // MSG-UM-08
        Assert.True(result.GetProperty("emailSent").GetBoolean());
        await using (var db = _api.Open())
        {
            Assert.Equal("Suspended", (await db.Users.SingleAsync(user => user.UserId == _api.BuyerId)).Status);
            var audit = Assert.Single(await db.AuditLogs.Where(log => log.EntityType == "User").ToListAsync());
            Assert.Equal(((long?)_api.BuyerId, "suspend", (long?)_api.AdminId), (audit.EntityId, audit.Action, audit.PerformedByUserId));
            Assert.Contains("Vi phạm chính sách", audit.Reason);
            var email = Assert.Single(await db.Notifications
                .Where(n => n.UserId == _api.BuyerId && n.DeliveryChannel == "Email").ToListAsync());
            Assert.Equal(("Tài khoản AgriSustain của bạn đã bị tạm ngưng", "Sent"), (email.Title, email.DeliveryStatus));
            Assert.Contains("Lý do: Vi phạm chính sách", email.Content);
            Assert.NotNull((await db.RefreshTokens.SingleAsync(token => token.TokenHash == "adm03-14")).RevokedAt);
        }

        var refused = await ApiAssert.Status(await _api.Anonymous().PostAsJsonAsync("api/auth/login", login),
            HttpStatusCode.Forbidden);
        Assert.Equal("Tài khoản đã bị tạm ngưng", refused.GetProperty("title").GetString());
        Assert.Contains("support@agrisustain.test", refused.GetProperty("detail").GetString()); // MSG-UM-11
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM03-17] Commit failure over HTTP: 500, account, audit, email and sessions all rolled back; retry works")]
    public async Task Users_SuspendCommitFails_NothingKept()
    {
        await using (var db = _api.Open())
        {
            db.RefreshTokens.Add(new RefreshToken { UserId = _api.BuyerId, TokenHash = "adm03-17",
                ExpiresAt = ApiHost.T0.AddDays(7), CreatedAt = ApiHost.T0 });
            await db.SaveChangesAsync();
        }
        string url = $"api/users/{_api.BuyerId}/status-actions";
        var request = new AccountActionRequest("suspend", "Vi phạm chính sách", true, "Active");
        _api.CommitFault.Enabled = true;

        var failed = await _api.Admin().PostAsJsonAsync(url, request);

        await ApiAssert.Problem(failed, HttpStatusCode.InternalServerError, "UNEXPECTED_ERROR");
        // The user update, audit insert and email insert reached SQL Server before the failure.
        Assert.True(_api.CommitFault.RowsWrittenBeforeFailure >= 3, $"rows written: {_api.CommitFault.RowsWrittenBeforeFailure}");
        await using (var db = _api.Open())
        {
            Assert.Equal("Active", (await db.Users.SingleAsync(user => user.UserId == _api.BuyerId)).Status);
            Assert.Empty(await db.AuditLogs.Where(log => log.EntityType == "User").ToListAsync());
            Assert.Empty(await db.Notifications.Where(n => n.UserId == _api.BuyerId).ToListAsync());
            Assert.Null((await db.RefreshTokens.SingleAsync(token => token.TokenHash == "adm03-17")).RevokedAt);
        }

        _api.CommitFault.Enabled = false;
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync(url, request), HttpStatusCode.OK);
        await using (var db = _api.Open())
        {
            Assert.Equal("Suspended", (await db.Users.SingleAsync(user => user.UserId == _api.BuyerId)).Status);
            Assert.Single(await db.AuditLogs.Where(log => log.EntityType == "User").ToListAsync());
        }
    }

    // ---------- UC-ADM-05 ----------

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #07] Farmer cannot open category management")]
    public async Task Categories_Farmer_Forbidden()
    {
        var response = await _api.As(_api.FarmerUserId, "Farmer").GetAsync("api/categories");

        await ApiAssert.Status(response, HttpStatusCode.Forbidden);
        Assert.DoesNotContain("Test produce", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(_api.AdministrationCalls, call => call.StartsWith("Service."));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #08] Category name of 101 characters is rejected")]
    public async Task Categories_LongName_FieldError()
    {
        var response = await _api.Admin().PostAsJsonAsync("api/categories",
            new CategoryRequest(new string('a', 101), null, true, false));

        ApiAssert.HasFieldError(await ApiAssert.Status(response, HttpStatusCode.BadRequest), "Name");
        await using (var db = _api.Open())
        {
            Assert.Equal(1, await db.Categories.CountAsync());
        }

        // Two-value BVA: 100 characters is the last valid length.
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/categories",
            new CategoryRequest(new string('a', 100), null, true, true)), HttpStatusCode.Created);
        await using var check = _api.Open();
        Assert.Equal(2, await check.Categories.CountAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #09] Deactivate without confirmation is rejected")]
    public async Task Categories_UnconfirmedDeactivate_Validation()
    {
        var response = await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/deactivate",
            new ConfirmationRequest(false, await CategoryVersion()));

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "VALIDATION");
        await using var db = _api.Open();
        Assert.True((await db.Categories.SingleAsync()).IsActive);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #10] Unsupported category operation does not match a route")]
    public async Task Categories_UnknownOperation_NotFound()
    {
        string version = await CategoryVersion();
        var response = await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/rename",
            new ConfirmationRequest(true, version));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(version, await CategoryVersion());
        Assert.DoesNotContain("Service.ChangeCategoryAsync", _api.AdministrationCalls);
        await using var db = _api.Open();
        Assert.Empty(await db.AuditLogs.Where(log => log.EntityType == "Category").ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #11] Archived category cannot be edited")]
    public async Task Categories_Archived_Conflict()
    {
        await ApiAssert.Problem(await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/delete",
            new ConfirmationRequest(true, await CategoryVersion())), HttpStatusCode.Conflict, "CATEGORY_IN_USE");
        await using (var db = _api.Open())
        {
            await db.Products.ExecuteUpdateAsync(set => set.SetProperty(product => product.IsPublished, false)
                .SetProperty(product => product.ApprovalStatus, "Rejected"));
        }

        // The product still references the category, so delete archives it (BR-CAT-04).
        var archived = await ApiAssert.Status(await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/delete",
            new ConfirmationRequest(true, await CategoryVersion())), HttpStatusCode.OK);
        Assert.Equal("archived", archived.GetProperty("outcome").GetString());
        var edit = await _api.Admin().PutAsJsonAsync($"api/categories/{_api.CategoryId}",
            new CategoryRequest("Tên mới", null, false, true, await CategoryVersion()));

        await ApiAssert.Problem(edit, HttpStatusCode.Conflict, "ARCHIVED");
        await using var check = _api.Open();
        Assert.Equal("Test produce", (await check.Categories.SingleAsync()).CategoryName);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #14] The removed archive operation no longer matches a route")]
    public async Task Categories_ArchiveRoute_NotFound()
    {
        var response = await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/archive",
            new ConfirmationRequest(true, await CategoryVersion()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM05-13] Create, search and delete a never-used category over HTTP and SQL")]
    public async Task Categories_CreateSearchDelete_Lifecycle()
    {
        var created = await _api.Admin().PostAsJsonAsync("api/categories",
            new CategoryRequest("Rau củ", "Rau ăn lá và củ", true, true));

        var body = await ApiAssert.Status(created, HttpStatusCode.Created);
        long id = body.GetProperty("id").GetInt64();
        Assert.EndsWith($"/api/categories/{id}", created.Headers.Location!.ToString());
        await using (var db = _api.Open())
        {
            var row = await db.Categories.SingleAsync(category => category.CategoryId == id);
            Assert.Equal(("Rau củ", true), (row.CategoryName, row.IsActive));
        }

        var found = await ApiAssert.Status(await _api.Admin().GetAsync("api/categories?keyword=rau"), HttpStatusCode.OK);
        Assert.Equal(["Rau củ"], found.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("name").GetString()));

        var version = body.GetProperty("version").GetString();
        var deleted = await ApiAssert.Status(await _api.Admin().PostAsJsonAsync($"api/categories/{id}/delete",
            new ConfirmationRequest(true, version)), HttpStatusCode.OK);
        Assert.Equal("deleted", deleted.GetProperty("outcome").GetString());
        Assert.Equal("Đã xóa danh mục Rau củ.", deleted.GetProperty("message").GetString());

        var after = await ApiAssert.Status(await _api.Admin().GetAsync("api/categories?keyword=rau"), HttpStatusCode.OK);
        Assert.Empty(after.GetProperty("items").EnumerateArray());
        await using var check = _api.Open();
        Assert.False(await check.Categories.AnyAsync(category => category.CategoryId == id));
        Assert.Equal(["Create", "delete"], await check.AuditLogs.Where(log => log.EntityType == "Category" && log.EntityId == id)
            .OrderBy(log => log.AuditLogId).Select(log => log.Action).ToListAsync());
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM05-15] The category list is alphabetical by name with the total count")]
    public async Task Categories_List_AlphabeticalWithTotal()
    {
        foreach (string name in new[] { "Trái cây", "Rau củ", "Ngũ cốc" })
        {
            await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/categories",
                new CategoryRequest(name, null, true, true)), HttpStatusCode.Created);
        }

        var page = await ApiAssert.Status(await _api.Admin().GetAsync("api/categories?page=1&pageSize=10"), HttpStatusCode.OK);

        Assert.Equal(["Ngũ cốc", "Rau củ", "Test produce", "Trái cây"],
            page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(4, page.GetProperty("total").GetInt32());
        Assert.Equal((1, 10), (page.GetProperty("pageNumber").GetInt32(), page.GetProperty("pageSize").GetInt32()));
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM05-16] A farmer cannot put a product into an inactive category, on create or on update")]
    public async Task Categories_Inactive_NotAssignableToProduct()
    {
        var other = await ApiAssert.Status(await _api.Admin().PostAsJsonAsync("api/categories",
            new CategoryRequest("Rau ăn lá", null, true, true)), HttpStatusCode.Created);
        long activeId = other.GetProperty("id").GetInt64();
        await using (var db = _api.Open())
        {
            await db.Products.Where(product => product.ProductId == _api.SpinachId)
                .ExecuteUpdateAsync(set => set.SetProperty(product => product.CategoryId, activeId));
        }
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/deactivate",
            new ConfirmationRequest(true, await CategoryVersion())), HttpStatusCode.OK);
        var farmer = _api.As(_api.FarmerUserId, "Farmer");
        int productsBefore;
        await using (var db = _api.Open()) productsBefore = await db.Products.CountAsync();
        var images = new List<ProductImageInput> { new("/media/products/test.jpg", true, "Ảnh") };

        var create = await farmer.PostAsJsonAsync("api/farmer/products", new ProductRequest("Cải ngọt", _api.CategoryId, "kg",
            "Cải ngọt sạch", 12_000, null, null, images) { FarmCertificateId = 1 });
        var createProblem = await ApiAssert.Status(create, HttpStatusCode.BadRequest);

        var detail = await ApiAssert.Status(await farmer.GetAsync($"api/farmer/products/{_api.SpinachId}"), HttpStatusCode.OK);
        var update = await farmer.PutAsJsonAsync($"api/farmer/products/{_api.SpinachId}", new ProductRequest("Cải bó xôi",
            _api.CategoryId, "kg", "Cải bó xôi", 15_000, null, null, images, detail.GetProperty("version").GetString())
            { FarmCertificateId = 1 });
        var updateProblem = await ApiAssert.Status(update, HttpStatusCode.BadRequest);

        foreach (var problem in new[] { createProblem, updateProblem })
        {
            Assert.Equal("VALIDATION", problem.GetProperty("code").GetString());
            Assert.True(problem.GetRawText().Contains("danh mục không hoạt động"), problem.GetRawText());
        }
        await using var check = _api.Open();
        Assert.Equal(productsBefore, await check.Products.CountAsync());
        Assert.Equal(activeId, (await check.Products.SingleAsync(product => product.ProductId == _api.SpinachId)).CategoryId);
        Assert.False(await check.Products.AnyAsync(product => product.ProductName == "Cải ngọt"));
    }

    [CommerceSqlFact(DisplayName = "[IT-ADM05-17] Deleting a used category with its own fee policy archives it, ends the policy and keeps fee history")]
    public async Task Categories_DeleteWithFeePolicy_ArchivesAndEndsPolicy()
    {
        var now = ApiHost.T0.UtcDateTime;
        var today = DateOnly.FromDateTime(now.AddHours(7));
        long policyId;
        decimal[] feesBefore;
        await using (var db = _api.Open())
        {
            var commission = new FeeType { FeeCode = "PLATFORM_COMMISSION", FeeName = "Hoa hồng", FeeGroup = FeeType.GroupPlatformCommission,
                RefundMode = FeeType.RefundProportional, Status = FeeType.StatusActive, CreatedAt = now };
            var policy = new FeePolicy { PolicyCode = "COM-CAT", Method = FeePolicy.MethodPercentage,
                CalculationBase = FeePolicy.BaseItemSubtotal, Rate = 10, OrderType = "Retail", AppliesToAllCategories = false,
                EffectiveFrom = today.AddDays(-10), ApprovalStatus = FeePolicy.ApprovalApproved, Reason = "test",
                CreatedByUserId = _api.FinanceId, CreatedAt = now, RequestKey = "adm05-17" };
            policy.Categories.Add(new FeePolicyCategory { CategoryId = _api.CategoryId });
            commission.Policies.Add(policy);
            db.FeeTypes.Add(commission);
            await db.SaveChangesAsync();
            policyId = policy.FeePolicyId;
            foreach (var item in await db.OrderItems.Where(x => x.SellerOrderId == _api.SellerOrderId).ToListAsync())
            {
                db.OrderItemFees.Add(new OrderItemFee { OrderItemId = item.OrderItemId, FeeTypeId = commission.FeeTypeId,
                    FeePolicyId = policyId, FeeCode = "PLATFORM_COMMISSION", FeeGroup = FeeType.GroupPlatformCommission,
                    RefundMode = FeeType.RefundProportional, CategoryId = _api.CategoryId, RateSnapshot = 10,
                    BaseAmount = item.SubTotal, Amount = item.SubTotal * 0.1m });
            }
            // No product is on sale any more, but they still reference the category (BR-CAT-04).
            await db.Products.ExecuteUpdateAsync(set => set.SetProperty(product => product.IsPublished, false));
            await db.SaveChangesAsync();
            feesBefore = await db.OrderItemFees.OrderBy(x => x.OrderItemFeeId).Select(x => x.Amount).ToArrayAsync();
        }
        Assert.NotEmpty(feesBefore);

        var result = await ApiAssert.Status(await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/delete",
            new ConfirmationRequest(true, await CategoryVersion())), HttpStatusCode.OK);

        Assert.Equal("archived", result.GetProperty("outcome").GetString());
        await using var check = _api.Open();
        var category = await check.Categories.SingleAsync(x => x.CategoryId == _api.CategoryId);
        Assert.False(category.IsActive);
        Assert.True((await check.CategorySettings.SingleAsync(x => x.CategoryId == _api.CategoryId)).IsArchived);
        var ended = await check.FeePolicies.SingleAsync(x => x.FeePolicyId == policyId);
        Assert.Equal((today, FeePolicy.ApprovalApproved), (ended.EffectiveTo, ended.ApprovalStatus));
        Assert.Equal(feesBefore, await check.OrderItemFees.OrderBy(x => x.OrderItemFeeId).Select(x => x.Amount).ToArrayAsync());
        Assert.All(await check.OrderItemFees.ToListAsync(), fee => Assert.Equal((policyId, (long?)_api.CategoryId, 0m),
            (fee.FeePolicyId, fee.CategoryId, fee.ReversedAmount)));
        Assert.Equal("archive", await check.AuditLogs.Where(log => log.EntityType == "Category")
            .OrderBy(log => log.AuditLogId).Select(log => log.Action).LastAsync());
    }

    private async Task<string> CategoryVersion() =>
        (await (await _api.Admin().GetAsync($"api/categories/{_api.CategoryId}"))
            .Content.ReadFromJsonAsync<CategoryDto>())!.Version;

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-05 #12] Product in a deactivated category can no longer be quoted")]
    public async Task Categories_Deactivated_BlocksCheckout()
    {
        await ApiAssert.Status(await _api.Admin().PostAsJsonAsync($"api/categories/{_api.CategoryId}/deactivate",
            new ConfirmationRequest(true, await CategoryVersion())), HttpStatusCode.OK);

        var quote = await _api.Buyer().PostAsJsonAsync("api/checkout/quotes", ApiHost.CheckoutInput());

        var problem = await ApiAssert.Problem(quote, HttpStatusCode.Conflict, "MSG88");
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        await using var db = _api.Open();
        Assert.Empty(await db.RetailCheckoutQuotes.ToListAsync());
    }
}
