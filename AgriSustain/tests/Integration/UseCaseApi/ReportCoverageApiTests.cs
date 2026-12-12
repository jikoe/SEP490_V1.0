using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Auth;
using AgriSustain.Application.DTOs.Marketplace;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

public sealed class ReportCoverageApiTests
{
    [CommerceSqlTheory]
    [Trait("UseCase", "UC-AUTH-06")]
    [InlineData("current-empty")]
    [InlineData("new-empty")]
    [InlineData("confirm-empty")]
    [InlineData("weak")]
    [InlineData("reuse")]
    [InlineData("mismatch")]
    public async Task InvalidPasswordChange_PreservesEveryStoredHash(string scenario)
    {
        await using var api = await ApiHost.StartAsync();
        await using var db = api.Open();
        var before = await db.Users.OrderBy(u => u.UserId).Select(u => u.PasswordHash).ToArrayAsync();
        var input = new ChangePasswordRequest(ApiHost.ResetPassword, "FreshPass123", "FreshPass123");
        input = scenario switch {
            "current-empty" => input with { CurrentPassword = "" },
            "new-empty" => input with { NewPassword = "" },
            "confirm-empty" => input with { ConfirmPassword = "" },
            "weak" => input with { NewPassword = "abc", ConfirmPassword = "abc" },
            "reuse" => input with { NewPassword = ApiHost.ResetPassword, ConfirmPassword = ApiHost.ResetPassword },
            _ => input with { ConfirmPassword = "OtherPass123" }
        };
        using var response = await api.As(api.ResetUserId, "RetailCustomer")
            .PostAsJsonAsync("api/auth/change-password", input);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await db.Users.OrderBy(u => u.UserId).Select(u => u.PasswordHash).ToArrayAsync());
    }

    [CommerceSqlTheory]
    [Trait("UseCase", "UC-MKT-01")]
    [InlineData("default")]
    [InlineData("product")]
    [InlineData("category-keyword")]
    [InlineData("category")]
    [InlineData("supplier")]
    [InlineData("region")]
    [InlineData("season")]
    [InlineData("price")]
    [InlineData("combined")]
    [InlineData("price-asc")]
    [InlineData("price-desc")]
    [InlineData("newest")]
    [InlineData("no-match")]
    public async Task Browse_FiltersAndSortsPersistedCatalogWithoutWrites(string scenario)
    {
        await using var api = await ApiHost.StartAsync();
        await using var db = api.Open();
        var products = await db.Products.OrderBy(p => p.BaseRetailPrice).ToArrayAsync();
        for (int i = 0; i < products.Length; i++) {
            products[i].OriginProvince = i == 0 ? "North" : "South";
            products[i].CreatedAt = ApiHost.T0.UtcDateTime.AddMinutes(i);
        }
        await db.SaveChangesAsync();
        var season = await db.CropSeasons.SingleAsync();
        long tomato = products[0].ProductId, spinach = products[1].ProductId, rice = products[2].ProductId;
        string query = scenario switch {
            "product" => "keyword=" + Uri.EscapeDataString("Cải bó xôi"),
            "category-keyword" => "keyword=Test%20produce",
            "category" => $"categoryId={api.CategoryId}",
            "supplier" => $"supplierId={products[0].FarmerProfileId}",
            "region" => "region=North",
            "season" => $"cropSeasonId={season.CropSeasonId}",
            "price" => "minPrice=15000&maxPrice=15000",
            "combined" => $"categoryId={api.CategoryId}&region=South&minPrice=15000&maxPrice=15000",
            "price-asc" => "sort=price-asc",
            "price-desc" => "sort=price-desc",
            "no-match" => "keyword=NO_MATCH_3UC",
            _ => "sort=newest"
        };
        long[] expected = scenario switch {
            "product" or "season" or "price" or "combined" => [spinach],
            "region" => [tomato], "supplier" => [spinach, tomato],
            "price-asc" => [tomato, spinach, rice], "no-match" => [],
            _ => [rice, spinach, tomato]
        };
        var result = await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>(
            "api/marketplace/products?" + query);
        Assert.True(result!.Success);
        Assert.Equal(expected, result.Data!.Items.Select(p => p.Id));
        Assert.Equal(expected.Length, result.Data.Total);
        if (scenario == "default") {
            var signedIn = await api.Buyer().GetFromJsonAsync<Result<MarketplacePageResponse>>(
                "api/marketplace/products?" + query);
            Assert.Equal(expected, signedIn!.Data!.Items.Select(p => p.Id));
        }
        Assert.Equal(3, await db.Products.CountAsync());
        Assert.Equal(1, await db.Orders.CountAsync());
        Assert.Equal(products.Select(p => p.BaseRetailPrice), await db.Products.OrderBy(p => p.BaseRetailPrice).Select(p => p.BaseRetailPrice).ToArrayAsync());
        Assert.Equal(20, await db.HarvestBatches.Select(b => b.AvailableQuantity).SingleAsync());
        if (scenario == "no-match") {
            var recovered = await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>("api/marketplace/products");
            Assert.Equal(3, recovered!.Data!.Total);
        }
    }

    [CommerceSqlTheory]
    [Trait("UseCase", "UC-MKT-02")]
    [InlineData("missing")]
    [InlineData("pending")]
    [InlineData("rejected")]
    [InlineData("unpublished")]
    [InlineData("inactive-category")]
    public async Task ProductDetail_HidesUnavailableProductAndRestoresCategory(string scenario)
    {
        await using var api = await ApiHost.StartAsync();
        await using var db = api.Open();
        var product = await db.Products.SingleAsync(p => p.ProductId == api.SpinachId);
        var category = await db.Categories.SingleAsync();
        if (scenario == "pending") product.ApprovalStatus = "Pending";
        if (scenario == "rejected") product.ApprovalStatus = "Rejected";
        if (scenario == "unpublished") product.IsPublished = false;
        if (scenario == "inactive-category") category.IsActive = false;
        await db.SaveChangesAsync();
        string path = $"api/marketplace/products/{(scenario == "missing" ? long.MaxValue : api.SpinachId)}";
        using var response = await api.Anonymous().GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        if (scenario == "inactive-category") {
            category.IsActive = true;
            await db.SaveChangesAsync();
            using var restored = await api.Anonymous().GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }
        Assert.Equal(20, await db.HarvestBatches.Select(b => b.AvailableQuantity).SingleAsync());
        Assert.Equal(1, await db.Orders.CountAsync());
    }
}
