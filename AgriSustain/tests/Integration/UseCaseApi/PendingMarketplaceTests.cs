using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Cart;
using AgriSustain.Application.DTOs.Marketplace;
using AgriSustain.Domain.Entities;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

public sealed class PendingMarketplaceTests
{
    [CommerceSqlFact, Trait("UseCase", "UC-MKT-01")]
    public async Task CertificateAndRatingFilters_UseValidCertificatesAndPublicReviews()
    {
        await using var api = await ApiHost.StartAsync();
        await using var db = api.Open();
        var products = await db.Products.OrderBy(p => p.BaseRetailPrice).ToArrayAsync();
        var items = await db.OrderItems.ToArrayAsync();
        var today = DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7));
        db.FarmCertificates.Add(Certificate(products[0].FarmerProfileId, "VietGAP", "Verified", today.AddDays(1)));
        db.FarmCertificates.Add(Certificate(products[2].FarmerProfileId, "VietGAP", "Verified", today.AddDays(-1)));
        foreach (var (product,rating) in new[]{(products[0],(byte)3),(products[1],(byte)5),(products[2],(byte)4)})
            db.ProductReviews.Add(Review(items.Single(i => i.ProductId == product.ProductId).OrderItemId, api.OtherBuyerId,rating));
        // A hidden one-star review must not alter the public average, filter or sort.
        var hidden=Review(0,api.OtherBuyerId,1,"Hidden");
        hidden.OrderItem=NewReviewItem(db,api.SellerOrderId,api.SpinachId);
        db.ProductReviews.Add(hidden);
        await db.SaveChangesAsync();
        api.Faults.Writes=0;
        var certified=(await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>(
            "api/marketplace/products?certifications=VietGAP"))!.Data!;
        Assert.Equal(new[]{products[0].ProductId,products[1].ProductId}.Order(),certified.Items.Select(p=>p.Id).Order());
        var rated=(await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>(
            "api/marketplace/products?minRating=4"))!.Data!;
        Assert.Equal(new[]{products[1].ProductId,products[2].ProductId}.Order(),rated.Items.Select(p=>p.Id).Order());
        var sorted=(await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>(
            "api/marketplace/products?sort=rating"))!.Data!;
        Assert.Equal(new[]{products[1].ProductId,products[2].ProductId,products[0].ProductId},sorted.Items.Select(p=>p.Id));
        Assert.Equal(5d,sorted.Items[0].Rating);
        Assert.Equal(1,sorted.Items[0].ReviewCount);
        Assert.Equal(0,api.Faults.Writes);
    }

    [CommerceSqlFact, Trait("UseCase","UC-MKT-02")]
    public async Task Detail_ReadsSnapshotCertificatesReviewsAndCardIdentityWithoutWrites()
    {
        await using var api=await ApiHost.StartAsync();
        await using var db=api.Open();
        var product=await db.Products.SingleAsync(p=>p.ProductId==api.SpinachId);
        product.Description="Fresh spinach description";product.WholesalePrice=12000;product.WholesaleMinQuantity=10;
        var batch=await db.HarvestBatches.SingleAsync();
        batch.ExpirationDate=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7)).AddDays(10);
        var today=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7));
        db.FarmCertificates.AddRange(Certificate(product.FarmerProfileId,"Valid","Verified",today.AddDays(1)),
            Certificate(product.FarmerProfileId,"Expired","Verified",today.AddDays(-1)),
            Certificate(product.FarmerProfileId,"Unverified","Pending",today.AddDays(1)));
        db.ProductReviews.Add(Review(api.SpinachItemId,api.OtherBuyerId,5));
        foreach(var (rating,status) in new[]{((byte)3,"Approved"),((byte)1,"Hidden")}) {
            var review=Review(0,api.OtherBuyerId,rating,status);review.OrderItem=NewReviewItem(db,api.SellerOrderId,api.SpinachId);
            db.ProductReviews.Add(review);
        }
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var catalog=(await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>("api/marketplace/products"))!.Data!;
        var card=catalog.Items.Single(p=>p.Id==api.SpinachId);
        var detail=(await api.Anonymous().GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{api.SpinachId}"))!.Data!;
        Assert.Equal(card.Id,detail.Product.Id);Assert.Equal(card.Name,detail.Product.Name);
        Assert.Equal(product.Description,detail.Description);Assert.Equal(product.BaseRetailPrice,detail.Product.Price);
        Assert.Equal(product.Unit,detail.Product.Unit);Assert.Equal(product.CategoryId,detail.Product.CategoryId);
        Assert.Equal(product.FarmerProfileId,detail.Product.SupplierId);Assert.Equal(20m,detail.Product.AvailableQuantity);
        Assert.Equal("Valid",Assert.Single(detail.Certificates).Type);
        Assert.Equal(new byte[]{3,5},detail.Reviews.Select(r=>r.Rating).Order());
        Assert.Equal(4d,detail.Product.Rating);Assert.Equal(2,detail.Product.ReviewCount);
        Assert.Equal(12000,detail.WholesalePrice);Assert.Equal(10,detail.WholesaleMinQuantity);
        Assert.Equal(0,api.Faults.Writes);
        // Read a second time using the same public identity to catch accidental writes on reload.
        Assert.NotNull(await api.Anonymous().GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{api.SpinachId}"));
        Assert.Equal(0,api.Faults.Writes);
    }

    [CommerceSqlTheory,Trait("UseCase","UC-MKT-02")]
    [InlineData("no-certificates")][InlineData("no-traceability")][InlineData("no-reviews")]
    [InlineData("multiple-batches")][InlineData("out-of-stock")][InlineData("expired-batch")]
    public async Task Detail_OptionalDataAndEligibleInventory(string scenario)
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var batch=await db.HarvestBatches.SingleAsync();
        batch.ExpirationDate=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7)).AddDays(10);
        batch.AvailableQuantity=scenario=="out-of-stock"?0:2.5m;
        if(scenario is "multiple-batches" or "expired-batch") db.HarvestBatches.Add(new HarvestBatch {
            ProductId=api.SpinachId,CropSeasonId=batch.CropSeasonId,BatchCode="SECOND",Status="Available",
            AvailableQuantity=1.5m,HarvestYield=1.5m,StockEnteredAt=api.Clock.Now.UtcDateTime,
            ExpirationDate=batch.ExpirationDate });
        if(scenario=="expired-batch")batch.ExpirationDate=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7)).AddDays(-1);
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var detail=(await api.Anonymous().GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{api.SpinachId}"))!.Data!;
        Assert.Equal(api.SpinachId,detail.Product.Id);Assert.NotEmpty(detail.Images);
        Assert.Empty(detail.Certificates);Assert.Empty(detail.Reviews);Assert.Equal(0,detail.Product.ReviewCount);
        Assert.Null(detail.Product.Rating);Assert.All(detail.Batches,b=>Assert.Null(b.TraceabilityUrl));
        var expected=scenario switch {"out-of-stock"=>0m,"multiple-batches"=>4m,"expired-batch"=>1.5m,_=>2.5m};
        Assert.Equal(expected,detail.Product.AvailableQuantity);
        Assert.Equal(expected,detail.Batches.Sum(b=>b.AvailableQuantity));Assert.Equal(0,api.Faults.Writes);
        if(scenario=="out-of-stock") {
            using var rejected=await api.Buyer().PostAsJsonAsync("api/cart/items",new CartItemRequest(api.SpinachId,api.BatchId,1));
            Assert.False(rejected.IsSuccessStatusCode);
            Assert.Equal(2m,await db.CartItems.Select(i=>i.Quantity).SingleAsync());
        }
    }

    [CommerceSqlFact,Trait("UseCase","UC-MKT-01"),Trait("UseCase","UC-MKT-02")]
    public async Task CatalogAndDetail_HandoffToCartMergesWithoutReservingInventory()
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var batch=await db.HarvestBatches.SingleAsync();batch.ExpirationDate=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7)).AddDays(10);
        db.CartItems.RemoveRange(await db.CartItems.ToArrayAsync());
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var card=(await api.Anonymous().GetFromJsonAsync<Result<MarketplacePageResponse>>("api/marketplace/products"))!.Data!.Items.Single(p=>p.Id==api.SpinachId);
        var detail=(await api.Anonymous().GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{card.Id}"))!.Data!;
        Assert.Equal(card.Id,detail.Product.Id);Assert.Equal(0,api.Faults.Writes);
        using var added=await api.Buyer().PostAsJsonAsync("api/cart/items",new CartItemRequest(card.Id,Assert.Single(detail.Batches).Id,1));
        Assert.True(added.IsSuccessStatusCode,await added.Content.ReadAsStringAsync());
        await using var saved=api.Open();var item=await saved.CartItems.SingleAsync();
        Assert.Equal(api.SpinachId,item.ProductId);Assert.Equal(1m,item.Quantity);
        Assert.Equal(20m,await saved.HarvestBatches.Select(b=>b.AvailableQuantity).SingleAsync());
        Assert.Equal(0m,await saved.HarvestBatches.Select(b=>b.ReservedQuantity).SingleAsync());
        Assert.Equal(1,await saved.Orders.CountAsync());
    }

    [CommerceSqlFact,Trait("UseCase","UC-MKT-02")]
    public async Task Detail_TraceabilityHandoffResolvesSameBatchAndProtectsPrivateFields()
    {
        await using var api=await ApiHost.StartAsync();await using var db=api.Open();
        var batch=await db.HarvestBatches.SingleAsync();batch.ExpirationDate=DateOnly.FromDateTime(api.Clock.Now.UtcDateTime.AddHours(7)).AddDays(10);
        db.TraceabilityQrcodes.Add(new TraceabilityQrcode { HarvestBatchId=api.BatchId,QrcontentString=batch.BatchCode,
            TargetUrl="/api/traceability?code="+batch.BatchCode,GeneratedAt=api.Clock.Now.UtcDateTime });
        await db.SaveChangesAsync();api.Faults.Writes=0;
        var detail=(await api.Anonymous().GetFromJsonAsync<Result<ProductDetailResponse>>($"api/marketplace/products/{api.SpinachId}"))!.Data!;
        Assert.Equal(0,api.Faults.Writes);
        string url=Assert.Single(detail.Batches).TraceabilityUrl!;
        using var response=await api.Anonymous().GetAsync(url);Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var json=await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(batch.BatchCode,json.GetProperty("batchCode").GetString());
        Assert.Equal(detail.Product.Name,json.GetProperty("productName").GetString());
        Assert.DoesNotContain("passwordHash",json.GetRawText(),StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("accountNumber",json.GetRawText(),StringComparison.OrdinalIgnoreCase);
        Assert.Equal(20m,await db.HarvestBatches.Select(b=>b.AvailableQuantity).SingleAsync());
        Assert.Equal(1,await db.TraceabilityQrcodes.Select(q=>q.ScanCount).SingleAsync());
    }

    [CommerceSqlFact,Trait("UseCase","UC-MKT-02")]
    public async Task Detail_PublicPayloadOmitsPrivateContactForGuestAndSignedInViewer()
    {
        await using var api=await ApiHost.StartAsync();
        // Current public DTO has the same privacy boundary for both identities.
        foreach(bool signedIn in new[]{false,true}) {
            using var response=await (signedIn?api.Buyer():api.Anonymous()).GetAsync($"api/marketplace/products/{api.SpinachId}");
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            var json=await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(api.SpinachId,json.GetProperty("data").GetProperty("product").GetProperty("id").GetInt64());
            foreach(string field in new[]{"phone","email","farmerContact","canViewFarmerContact","passwordHash","accountNumber"})
                Assert.DoesNotContain('"'+field+'"',json.GetRawText(),StringComparison.OrdinalIgnoreCase);
        }
    }

    private static FarmCertificate Certificate(long farmer,string type,string status,DateOnly expiry) => new() {
        FarmerProfileId=farmer,CertificateType=type,CertificateNumber=Guid.NewGuid().ToString("N"),
        IssuedBy="Test authority",IssueDate=expiry.AddYears(-1),ExpiryDate=expiry,
        VerificationStatus=status,DocumentUrl="/test-certificate.pdf"
    };
    private static ProductReview Review(long item,long user,byte rating,string status="Approved") => new() {
        OrderItemId=item,UserId=user,RatingStars=rating,Comment="Test review",ReviewDate=ApiHost.T0.UtcDateTime,
        IsPurchasedVerified=true,ModerationStatus=status
    };
    private static OrderItem NewReviewItem(AgriSustain.Infrastructure.Data.AgriSustainContext db,long seller,long product) {
        var item=new OrderItem { SellerOrderId=seller,ProductId=product,ProductNameSnapshot="Review item",
            UnitSnapshot="kg",Quantity=1,UnitPriceSnapshot=10000,SubTotal=10000,ItemStatus="Completed" };
        db.OrderItems.Add(item);return item;
    }
}
