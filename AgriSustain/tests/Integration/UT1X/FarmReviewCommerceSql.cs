using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Cart;
using AgriSustain.Application.DTOs.Products;
using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed partial class CommerceSqlTests
{
    [CommerceSqlFact, Trait("CaseId","IT-FAR-03-UI-002")]
    public async Task FarmReview_RejectCorrectAndResubmit()
    {
        await using var f = await CommerceDatabase.Create();
        await f.Edit(async db => {
            var product = await db.Products.SingleAsync();
            product.ApprovalStatus = "Rejected";
            product.IsPublished = false;
        });
        var url = $"api/farmer/products/{f.ProductId}";
        var current = await Ok<ProductResponse>(await f.Farmer().GetAsync(url));
        var request = f.ProductRequest(current.Version) with { Description = "Corrected product description" };
        await using var db = f.Open();
        var prior = await db.AuditLogs.CountAsync();
        using var bad = await f.Farmer().PutAsJsonAsync(url, request with { ProductName = "" });
        await Error(bad, HttpStatusCode.BadRequest);
        Assert.Contains("productName",await bad.Content.ReadAsStringAsync(),StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Rejected",(await db.Products.AsNoTracking().SingleAsync()).ApprovalStatus);
        Assert.Equal(prior,await db.AuditLogs.CountAsync());
        var saved = await Ok<ProductResponse>(await f.Farmer().PutAsJsonAsync(url,request));
        Assert.Equal(f.ProductId,saved.ProductId);
        var persisted = await db.Products.AsNoTracking().SingleAsync();
        Assert.Equal("Pending",persisted.ApprovalStatus);
        Assert.False(persisted.IsPublished);
        Assert.Equal(request.Description,persisted.Description);
        Assert.True(await db.AuditLogs.CountAsync()>prior);
        Assert.True(await db.AuditLogs.AnyAsync(a=>a.EntityType=="Product" && a.EntityId==f.ProductId));
    }

    [CommerceSqlTheory, Trait("UseCase","UC-RC-01")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FarmReview_PrepareAndReprice(bool soldOut)
    {
        await using var f = await CommerceDatabase.Create();
        var buyer = f.Buyer();
        var cart = await Ok<CartResponse>(await buyer.GetAsync("api/cart"));
        await using var db = f.Open();
        var orders = await db.Orders.CountAsync();
        var payments = await db.PaymentTransactions.CountAsync();
        var reserved = (await db.HarvestBatches.AsNoTracking().SingleAsync()).ReservedQuantity;
        if(soldOut) await f.Edit(async edit => {
            (await edit.HarvestBatches.SingleAsync()).AvailableQuantity = 0;
            (await edit.Products.SingleAsync()).BaseRetailPrice = 32000;
        });
        var result = await Ok<CartResponse>(await buyer.PostAsJsonAsync("api/cart/prepare-checkout",
            new PrepareCheckoutRequest(cart.ReviewToken)));
        var line = Assert.Single(result.Items);
        Assert.Equal(!soldOut,result.CanProceedToCheckout);
        Assert.Equal(!soldOut,line.IsSelected);
        Assert.Equal(!soldOut,line.IsAvailable);
        Assert.Equal(soldOut ? 0 : cart.SelectedSubtotal,result.SelectedSubtotal);
        if(soldOut)
        {
            Assert.NotEmpty(result.Messages);
            Assert.Equal(0,line.AvailableQuantity);
            Assert.Equal(32000,line.RetailPrice);
        }
        var saved = await db.CartItems.SingleAsync();
        Assert.Equal(!soldOut,saved.IsSelected);
        Assert.Equal(2,saved.Quantity);
        Assert.Equal(orders,await db.Orders.CountAsync());
        Assert.Equal(payments,await db.PaymentTransactions.CountAsync());
        Assert.Equal(reserved,(await db.HarvestBatches.AsNoTracking().SingleAsync()).ReservedQuantity);
    }
}
