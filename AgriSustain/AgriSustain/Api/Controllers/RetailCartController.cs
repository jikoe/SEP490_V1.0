using AgriSustain.Application.DTOs.Cart;
using AgriSustain.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>UC-RC-01 Manage Shopping Cart.</summary>
[Route("api/cart")]
[Authorize(Roles = "RetailCustomer")]
public sealed class RetailCartController(IRetailCartService service, ICurrentActor actor)
    : FeatureControllerBase
{
    /// <summary>GET — the cart with current availability and prices; read-only.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAsync(CancellationToken cancellationToken) =>
        Ok(await service.GetCartAsync(actor.UserId, cancellationToken));

    /// <summary>POST — opening the cart: refreshes and saves availability and prices.</summary>
    [HttpPost("refresh")]
    public async Task<IActionResult> RefreshAsync(CancellationToken cancellationToken) =>
        Ok(await service.RefreshCartAsync(actor.UserId, cancellationToken));

    [HttpPost("items")]
    public async Task<IActionResult> AddAsync(
        CartItemRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.AddItemAsync(actor.UserId, request, cancellationToken));

    [HttpPut("items/{id:long}/quantity")]
    public async Task<IActionResult> QuantityAsync(
        long id,
        QuantityRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.ChangeQuantityAsync(
            actor.UserId,
            id,
            request.Quantity,
            cancellationToken));

    [HttpPut("selection")]
    public async Task<IActionResult> SelectionAsync(
        CartSelectionRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.SelectItemsAsync(actor.UserId, request, cancellationToken));

    [HttpPost("remove-items")]
    public async Task<IActionResult> RemoveAsync(
        RemoveCartItemsRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.RemoveItemsAsync(actor.UserId, request.ItemIds, cancellationToken));

    [HttpPost("prepare-checkout")]
    public async Task<IActionResult> PrepareAsync(
        PrepareCheckoutRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.PrepareCheckoutAsync(
            actor.UserId,
            request.ReviewToken,
            cancellationToken));
}
