using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Cart;

namespace AgriSustain.Application.Interfaces;

/// <summary>UC-RC-01 Manage Shopping Cart for a RetailCustomer.</summary>
public interface IRetailCartService
{
    /// <summary>Reads the cart and its availability; never changes stored data.</summary>
    Task<CartResponse> GetCartAsync(long userId, CancellationToken cancellationToken);

    /// <summary>Opening the cart (step 2): refreshes and saves availability and prices.</summary>
    Task<CartResponse> RefreshCartAsync(long userId, CancellationToken cancellationToken);

    Task<FeatureResult<CartResponse>> AddItemAsync(
        long userId,
        CartItemRequest request,
        CancellationToken cancellationToken);

    Task<FeatureResult<CartResponse>> ChangeQuantityAsync(
        long userId,
        long id,
        decimal quantity,
        CancellationToken cancellationToken);

    Task<FeatureResult<CartResponse>> SelectItemsAsync(
        long userId,
        CartSelectionRequest input,
        CancellationToken cancellationToken);

    Task<FeatureResult<CartResponse>> RemoveItemsAsync(
        long userId,
        long[] ids,
        CancellationToken cancellationToken);

    Task<FeatureResult<CartResponse>> PrepareCheckoutAsync(
        long userId,
        string reviewToken,
        CancellationToken cancellationToken);
}
