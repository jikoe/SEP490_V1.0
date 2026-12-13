using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Cart;
using AgriSustain.Application.Interfaces;
using AgriSustain.Domain.Entities;

namespace AgriSustain.Application.Services;

public sealed class RetailCartService(
    IRetailCartRepository repository,
    IUnitOfWork unitOfWork,
    CartPricingService pricing,
    TimeProvider clock
) : IRetailCartService
{
    /// <summary>
    /// GET api/cart (cart badge): the cart as it would look after the refresh in step 2,
    /// worked out on the loaded copy only, so nothing is saved (coding standard §12).
    /// </summary>
    public async Task<CartResponse> GetCartAsync(long userId, CancellationToken cancellationToken)
    {
        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        var messages = pricing.Availability.ReconcileAvailability(cart);
        return pricing.Calculate(cart, messages);
    }

    /// <summary>
    /// POST api/cart/refresh, sent when the customer opens the cart (UC-RC-01 step 2):
    /// refreshes current prices and saleable stock, caps quantities (AF6), deselects
    /// unavailable lines (AF8) and saves the result, as the postcondition requires.
    /// </summary>
    public async Task<CartResponse> RefreshCartAsync(
        long userId,
        CancellationToken cancellationToken
    )
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        var messages = pricing.Availability.ReconcileAvailability(cart);
        if (messages.Count > 0 && cart is not null)
        {
            cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return pricing.Calculate(cart, messages);
    }

    public async Task<FeatureResult<CartResponse>> AddItemAsync(
        long userId,
        CartItemRequest request,
        CancellationToken cancellationToken
    )
    {
        if (request.ProductId <= 0 || request.HarvestBatchId < 0 || request.Quantity <= 0)
        {
            return Fail(
                "VALIDATION",
                request.Quantity <= 0
                    ? CartMessages.InvalidQuantity("đơn vị bán")
                    : "Chọn sản phẩm và lô hàng hợp lệ."
            );
        }

        if (request.HarvestBatchId == 0)
        {
            return await AddProductAsync(userId, request, cancellationToken);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var batch = await repository.GetOfferAsync(
            request.ProductId,
            request.HarvestBatchId,
            cancellationToken
        );
        if (batch is null || !pricing.Availability.ValidateLine(batch.Product, batch))
        {
            return Fail(
                "CONFLICT",
                CartMessages.Unavailable(batch?.Product.ProductName ?? "Sản phẩm đã chọn")
            );
        }

        if (!pricing.Availability.ValidateQuantity(request.Quantity, batch.Product.Unit))
        {
            return Fail("VALIDATION", CartMessages.InvalidQuantity(batch.Product.Unit));
        }

        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        if (cart is null)
        {
            cart = new Cart { UserId = userId, UpdatedAt = clock.GetUtcNow().UtcDateTime };
            repository.Add(cart);
        }

        var item = cart.FindLine(request.ProductId, request.HarvestBatchId);
        if (item is null && cart.CartItems.Count >= Cart.MaxLines)
        {
            return Fail("VALIDATION", CartMessages.TooManyLines);
        }

        decimal desired = (item?.Quantity ?? 0) + request.Quantity;
        decimal quantity = decimal.Min(desired, pricing.Availability.MaximumQuantity(batch));
        if (!RetailPricing.IsSellingPriceValid(batch.Product, quantity))
            return Fail("CONFLICT", CartMessages.Unavailable(batch.Product.ProductName));
        if (item is null)
        {
            item = new CartItem
            {
                ProductId = request.ProductId,
                HarvestBatchId = request.HarvestBatchId,
                Product = batch.Product,
                HarvestBatch = batch,
                IsSelected = true,
                AddedAt = clock.GetUtcNow().UtcDateTime,
            };
            cart.CartItems.Add(item);
        }

        item.ChangeQuantity(quantity);
        cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await unitOfWork.CommitAsync(cancellationToken);
        return FeatureResult<CartResponse>.Ok(
            pricing.Calculate(
                cart,
                new[]
                {
                    desired > quantity
                        ? CartMessages.Adjusted(
                            batch.Product.ProductName,
                            batch.AvailableQuantity,
                            quantity,
                            batch.Product.Unit
                        )
                        : CartMessages.Added,
                }
            )
        );
    }

    private async Task<FeatureResult<CartResponse>> AddProductAsync(
        long userId,
        CartItemRequest request,
        CancellationToken cancellationToken
    )
    {
        // Catalog quick-add chooses one actual batch; it never merges batches into one line.
        var batch = (await repository.GetOffersAsync(request.ProductId, cancellationToken))
            .Where(x => pricing.Availability.ValidateLine(x.Product, x))
            .OrderBy(x => !x.ExpirationDate.HasValue)
            .ThenBy(x => x.ExpirationDate)
            .ThenBy(x => x.HarvestBatchId)
            .FirstOrDefault();
        return batch is null
            ? Fail("CONFLICT", CartMessages.Unavailable("Sản phẩm đã chọn"))
            : await AddItemAsync(
                userId,
                request with
                {
                    HarvestBatchId = batch.HarvestBatchId,
                },
                cancellationToken
            );
    }

    public async Task<FeatureResult<CartResponse>> ChangeQuantityAsync(
        long userId,
        long id,
        decimal quantity,
        CancellationToken cancellationToken
    )
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        var item = cart?.CartItems.SingleOrDefault(x => x.CartItemId == id);
        if (cart is null || item is null)
        {
            if (await repository.BelongsToAnotherCustomerAsync(userId, [id], cancellationToken))
            {
                return Fail("FORBIDDEN", CartMessages.AccessDenied);
            }

            return Fail("NOT_FOUND", "Không tìm thấy sản phẩm trong giỏ của bạn.");
        }

        if (!pricing.Availability.ValidateQuantity(quantity, item.Product.Unit))
        {
            string message = CartMessages.InvalidQuantity(item.Product.Unit);
            return new(default, new FeatureError("VALIDATION", message,
                new Dictionary<string, string[]> { ["quantity"] = [message] }));
        }

        var messages = new List<string>();
        if (!pricing.Availability.ValidateLine(item.Product, item.HarvestBatch))
        {
            item.DeselectUnavailable();
            messages.Add(CartMessages.Unavailable(item.Product.ProductName));
        }
        else if (item.HarvestBatch is { } batch)
        {
            decimal previousPrice = pricing
                .Calculate(cart)
                .Items.Single(x => x.CartItemId == id)
                .UnitPrice;
            decimal accepted = pricing.Availability.NormalizeQuantity(
                quantity, item.Product.Unit, batch.AvailableQuantity
            );
            if (!RetailPricing.IsSellingPriceValid(item.Product, accepted))
            {
                item.DeselectUnavailable();
                cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
                await repository.SaveCartAsync(cart, unitOfWork, cancellationToken);
                return FeatureResult<CartResponse>.Ok(
                    pricing.Calculate(cart, [CartMessages.Unavailable(item.Product.ProductName)])
                );
            }
            item.ChangeQuantity(accepted);
            if (quantity > item.Quantity)
            {
                messages.Add(
                    CartMessages.Adjusted(
                        item.Product.ProductName,
                        batch.AvailableQuantity,
                        item.Quantity,
                        item.Product.Unit
                    )
                );
            }

            decimal currentPrice = pricing
                .Calculate(cart)
                .Items.Single(x => x.CartItemId == id)
                .UnitPrice;
            if (previousPrice != currentPrice)
            {
                messages.Add(
                    currentPrice < previousPrice
                        ? CartMessages.WholesaleApplied
                        : CartMessages.RetailRestored
                );
            }
        }

        cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await unitOfWork.CommitAsync(cancellationToken);
        return FeatureResult<CartResponse>.Ok(pricing.Calculate(cart, messages));
    }

    public async Task<FeatureResult<CartResponse>> SetSelectionAsync(
        long userId,
        CartSelectionRequest request,
        bool remove,
        CancellationToken cancellationToken
    )
    {
        if (request.ItemIds is not { Length: > 0 and <= Cart.MaxLines }
            || request.ItemIds.Any(id => id <= 0))
        {
            return Fail("VALIDATION", CartMessages.InvalidSelection);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        var ids = request.ItemIds.Distinct().ToHashSet();
        if (cart is null || ids.Any(id => !cart.CartItems.Any(x => x.CartItemId == id)))
        {
            if (await repository.BelongsToAnotherCustomerAsync(userId, ids, cancellationToken))
            {
                return Fail("FORBIDDEN", CartMessages.AccessDenied);
            }

            return Fail("NOT_FOUND", "Không tìm thấy dòng trong giỏ hàng của bạn.");
        }

        foreach (var item in cart.CartItems.Where(x => ids.Contains(x.CartItemId)).ToArray())
        {
            if (remove)
            {
                repository.Remove(item);
                cart.RemoveLines(new[] { item.CartItemId });
            }
            else
            {
                item.SetSelected(
                    request.IsSelected
                        && pricing.Availability.ValidateLine(item.Product, item.HarvestBatch)
                        && RetailPricing.IsSellingPriceValid(item.Product, item.Quantity)
                );
            }
        }

        var selectionMessages = remove
            ? new List<string> { CartMessages.Removed(ids.Count) }
            : pricing.Availability.ReconcileAvailability(cart).ToList();
        cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await unitOfWork.CommitAsync(cancellationToken);
        return FeatureResult<CartResponse>.Ok(pricing.Calculate(cart, selectionMessages));
    }

    public async Task<FeatureResult<CartResponse>> PrepareCheckoutAsync(
        long userId,
        string reviewToken,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(reviewToken) || reviewToken.Length != 64)
        {
            return Fail("VALIDATION", "Vui lòng tải lại và kiểm tra giỏ hàng.");
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var cart = await repository.GetOwnedAsync(userId, cancellationToken);
        var messages = pricing
            .Availability.ReconcileAvailability(cart, selectedOnly: true)
            .ToList();
        bool changed = messages.Count > 0;

        // AF6, AF8, AF9: anything detected here keeps the customer in the cart to review it
        // and click Proceed to Checkout again.
        var result = pricing.Calculate(cart);
        if (!pricing.Availability.CompareSelection(reviewToken, result.ReviewToken) && !changed)
        {
            changed = true;
            messages.Add(CartMessages.PriceChanged);
        }

        if (result.SelectedCount == 0)
        {
            messages.Add(CartMessages.NoSelection);
        }

        if (changed && cart is not null)
        {
            cart.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return FeatureResult<CartResponse>.Ok(
            pricing.Calculate(cart, messages, !changed && result.SelectedCount > 0)
        );
    }

    public Task<FeatureResult<CartResponse>> SelectItemsAsync(
        long userId,
        CartSelectionRequest input,
        CancellationToken cancellationToken
    ) => SetSelectionAsync(userId, input, false, cancellationToken);

    public Task<FeatureResult<CartResponse>> RemoveItemsAsync(
        long userId,
        long[] ids,
        CancellationToken cancellationToken
    ) => SetSelectionAsync(
        userId,
        new CartSelectionRequest(ids, false),
        true,
        cancellationToken);

    private static FeatureResult<CartResponse> Fail(string code, string message) =>
        FeatureResult<CartResponse>.Fail(code, message);
}
