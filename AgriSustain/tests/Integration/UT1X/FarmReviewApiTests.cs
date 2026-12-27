using AgriSustain.Application.DTOs.Products;
using AgriSustain.UnitTests.UT1X;
using AgriSustain.Application.Common;
using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Cart;
using AgriSustain.Application.DTOs.Orders;
using Xunit;

namespace AgriSustain.IntegrationTests.UT1X;

public sealed partial class CommerceApiTests
{
    [Fact, Trait("CaseId","IT-RC-01-UI-001")]
    public async Task FarmReview_PreparePreservesCartAndStock()
    {
        await using var api = await Api.Create(102, "RetailCustomer");
        api.Data.AddCartLine(quantity: 2);
        var before = await Read<CartResponse>(await api.Client.GetAsync("api/cart"));
        var stock = api.Data.Batch.ReservedQuantity;
        var after = await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/prepare-checkout",
            new PrepareCheckoutRequest(before.ReviewToken)));
        Assert.True(after.CanProceedToCheckout);
        Assert.Equal(before.SelectedSubtotal, after.SelectedSubtotal);
        Assert.Equal(2, Assert.Single(api.Data.Cart.CartItems).Quantity);
        Assert.Equal(stock, api.Data.Batch.ReservedQuantity);
        Assert.Empty(api.Data.Orders.Movements);
    }

    [Fact, Trait("CaseId","IT-FAR-06-UI-004")]
    public async Task FarmReview_OutOfOrderDispatchCannotShip()
    {
        await using var api = await Api.Create();
        var stock = api.Data.Batch.ReservedQuantity;
        var response = await api.Client.PostAsJsonAsync("api/farmer/orders/501/dispatch",api.Data.Action());
        Assert.Contains(response.StatusCode,new[] { HttpStatusCode.Conflict, HttpStatusCode.BadRequest });
        Assert.Equal("Pending",api.Data.Seller.Status);
        Assert.Empty(api.Data.Seller.Shipments);
        Assert.Empty(api.Data.Orders.Movements);
        Assert.Equal(stock,api.Data.Batch.ReservedQuantity);
    }

    [Fact, Trait("CaseId","IT-FAR-03-UI-004")]
    public async Task FarmReview_UnsupportedUnitLeavesStateIntact()
    {
        await using var api = await Api.Create();
        var original = api.Data.Product.Unit;
        await Error(await api.Client.PostAsJsonAsync("api/farmer/products",
            api.Data.Request with { Unit = "not-a-unit" }), HttpStatusCode.BadRequest, "VALIDATION");
        Assert.Equal(original,api.Data.Product.Unit);
        Assert.Equal(0,api.Data.Work.Commits);
        Assert.Equal(0,api.Data.Products.Adds);
    }

    [Fact, Trait("CaseId","IT-RC-01-UI-003")]
    public async Task FarmReview_MixedSelectionAndRemoval()
    {
        await using var api=await Api.Create(102,"RetailCustomer");
        api.Data.AddCartLine(701);
        api.Data.AddCartLine(702);
        api.Data.AddCartLine(703,selected:false);
        var saved=await Read<CartResponse>(await api.Client.GetAsync("api/cart"));
        var prepared=await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/prepare-checkout",new PrepareCheckoutRequest(saved.ReviewToken)));
        Assert.True(prepared.CanProceedToCheckout);
        Assert.Equal(2,prepared.SelectedCount);
        Assert.Equal(180000,prepared.SelectedSubtotal);
        Assert.Equal(3,api.Data.Cart.CartItems.Count);
        var result=await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/remove-items",new RemoveCartItemsRequest([701,702])));
        Assert.Contains(CartMessages.Removed(2),result.Messages);
        Assert.Equal(2,api.Data.Carts.Removals);
        var remaining=await Read<CartResponse>(await api.Client.GetAsync("api/cart"));
        Assert.Equal(703,Assert.Single(remaining.Items).CartItemId);
        Assert.Equal(0,remaining.SelectedSubtotal);
    }

    [Theory, Trait("CaseId","IT-RC-01-UI-002")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-5)]
    [InlineData(1.5)]
    public async Task FarmReview_QuantityErrorOnLine(double number)
    {
        await using var api=await Api.Create(102,"RetailCustomer");
        api.Data.AddCartLine();
        using var response=await api.Client.PutAsJsonAsync("api/cart/items/701/quantity",new QuantityRequest((decimal)number));
        Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        var body=await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Contains(CartMessages.InvalidQuantity(api.Data.Product.Unit),body.ToString());
        Assert.Equal(3,Assert.Single(api.Data.Cart.CartItems).Quantity);
        Assert.Equal(0,api.Data.Work.Commits);
    }

    [Fact, Trait("CaseId","IT-FAR-03-UI-004")]
    public async Task FarmReview_LockedProductUnit()
    {
        await using var api=await Api.Create();
        api.Data.Products.UnitLocked=true;
        var original=api.Data.Product.Unit;
        using var response=await api.Client.PutAsJsonAsync("api/farmer/products/301",
            api.Data.Request with { Version=ProductDouble.Version,Unit=original=="kg"?"g":"kg" });
        Assert.Equal(HttpStatusCode.Conflict,response.StatusCode);
        Assert.Contains(ProductListingMessages.MSG79,(await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).ToString());
        Assert.Equal(original,api.Data.Product.Unit);
        Assert.Equal(0,api.Data.Work.Commits);
    }

    [Fact, Trait("CaseId","IT-FAR-03-UI-002")]
    public async Task FarmReview_ResubmissionMessage()
    {
        await using var api=await Api.Create();
        api.Data.Product.ApprovalStatus="Rejected";
        api.Data.Product.IsPublished=false;
        var result=await Read<ProductResponse>(await api.Client.PutAsJsonAsync("api/farmer/products/301",
            api.Data.Request with { Version=ProductDouble.Version,Description="Corrected product description" }));
        Assert.Equal(ProductListingMessages.MSG71,result.Message);
        Assert.Equal(301,result.ProductId);
    }

    [Fact, Trait("CaseId","IT-FAR-06-UI-002")]
    public async Task FarmReview_PackingSlipUsesSavedLine()
    {
        await using var api=await Api.Create();
        var seller=api.Data.Seller;
        seller.Status="Confirmed";
        var original=Assert.Single(seller.OrderItems);
        var allocation=Assert.Single(original.OrderItemBatchAllocations);
        var secondBatch=api.Data.NewBatch(402);
        var second=new AgriSustain.Domain.Entities.OrderItem {
            OrderItemId=2,ProductId=301,Product=api.Data.Product,SellerOrder=seller,SellerOrderId=501,
            ProductNameSnapshot="Tomato",UnitSnapshot="kg",Quantity=2,UnitPriceSnapshot=26000,SubTotal=52000
        };
        second.OrderItemBatchAllocations.Add(new AgriSustain.Domain.Entities.OrderItemBatchAllocation {
            HarvestBatchId=402,HarvestBatch=secondBatch,OrderItem=second,OrderItemId=2,AllocatedQuantity=2
        });
        seller.OrderItems.Add(second);
        seller.Order.VoucherCodeSnapshot="TEST10";
        seller.Subtotal=202000;
        seller.DeliveryFee=20000;
        seller.DiscountShare=10000;
        seller.FinalAmount=212000;
        api.Data.Product.BaseRetailPrice=41000;
        var slip=await Read<PackingSlipResponse>(await api.Client.GetAsync("api/farmer/orders/501/packing-slip"));
        Assert.Equal(2,slip.Items.Count);
        Assert.Equal("TEST10",slip.VoucherCode);
        Assert.Equal(202000,slip.Subtotal);
        var other=Assert.Single(slip.Items,x=>x.BatchCode=="BATCH-402");
        Assert.Equal(2,other.Quantity);
        Assert.Equal(26000,other.UnitPrice);
        Assert.Equal(52000,other.LineAmount);
        var line=Assert.Single(slip.Items,x=>x.BatchCode=="BATCH-401");
        Assert.Equal(original.ProductNameSnapshot,line.ProductName);
        Assert.Equal(original.UnitSnapshot,line.Unit);
        Assert.Equal(5,line.Quantity);
        Assert.Equal(30000,line.UnitPrice);
        Assert.Equal(150000,line.LineAmount);
        Assert.Equal("BATCH-401",line.BatchCode);
        Assert.Equal(allocation.HarvestBatch!.ExpirationDate,line.ExpirationDate);
        Assert.Equal(seller.DeliveryFee,slip.DeliveryFee);
        Assert.Equal(seller.DiscountShare,slip.DiscountShare);
        Assert.Equal(seller.FinalAmount,slip.FinalAmount);
        Assert.Equal("Confirmed",seller.Status);
        Assert.Empty(api.Data.Orders.Audits);
        Assert.Equal(0,api.Data.Work.Commits);
    }

    [Fact, Trait("CaseId","IT-RC-01-UI-004")]
    public async Task FarmReview_StaleCartKeepsOtherBatch()
    {
        await using var api=await Api.Create(102,"RetailCustomer");
        api.Data.AddCartLine(701,quantity:2);
        api.Data.AddCartLine(702,quantity:3,batch:api.Data.NewBatch(402));
        var cart=await Read<CartResponse>(await api.Client.GetAsync("api/cart"));
        api.Data.Product.BaseRetailPrice=32000;
        api.Data.Batch.AvailableQuantity=0;
        var changed=await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/prepare-checkout",new PrepareCheckoutRequest(cart.ReviewToken)));
        Assert.False(changed.CanProceedToCheckout);
        Assert.Contains(CartMessages.Unavailable(api.Data.Product.ProductName),changed.Messages);
        var stale=Assert.Single(changed.Items,x=>x.CartItemId==701);
        Assert.False(stale.IsAvailable);
        Assert.False(stale.IsSelected);
        Assert.Equal(0,stale.AvailableQuantity);
        Assert.Equal(32000,stale.RetailPrice);
        Assert.True(Assert.Single(changed.Items,x=>x.CartItemId==702).IsSelected);
        Assert.Equal(96000,changed.SelectedSubtotal);
        var kept=await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/remove-items",new RemoveCartItemsRequest([701])));
        Assert.Equal(702,Assert.Single(kept.Items).CartItemId);
        var next=await Read<CartResponse>(await api.Client.PostAsJsonAsync("api/cart/prepare-checkout",new PrepareCheckoutRequest(kept.ReviewToken)));
        Assert.True(next.CanProceedToCheckout);
        Assert.Equal(96000,next.SelectedSubtotal);
    }
}
