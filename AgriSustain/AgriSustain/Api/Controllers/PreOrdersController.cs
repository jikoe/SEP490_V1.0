using AgriSustain.Application.DTOs.Checkout;
using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>
/// UC-RC-09 Place and Manage Pre-Order (screen 53) and the product-page badge of UC-MKT-02.
/// </summary>
[Route("api/preorders")]
public sealed class PreOrdersController(IRetailPreOrderService service) : UseCaseControllerBase
{
    /// <summary>
    /// GET products/{productId}/campaign — the product's campaign, or 204 when it has none.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("products/{productId:long}/campaign")]
    public async Task<IActionResult> ForProductAsync(
        long productId,
        CancellationToken cancellationToken)
    {
        var result = await service.ForProductAsync(productId, cancellationToken);
        return result.IsSuccess && result.Value is null ? NoContent() : Respond(result);
    }

    /// <summary>GET campaigns/{id} — what the pre-order screen shows.</summary>
    [AllowAnonymous]
    [HttpGet("campaigns/{id:long}")]
    public async Task<IActionResult> CampaignAsync(long id, CancellationToken cancellationToken) =>
        Respond(await service.CampaignAsync(id, cancellationToken));

    /// <summary>
    /// POST quotes — quantity, address and Goship delivery fee; stored for 5 minutes.
    /// </summary>
    [Authorize(Policy = "RetailCustomer")]
    [HttpPost("quotes")]
    public async Task<IActionResult> QuoteAsync(
        PreOrderQuoteRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.QuoteAsync(request, cancellationToken));

    /// <summary>
    /// POST — place the pre-order from an accepted quote; 201 for a new order,
    /// 200 for a repeat (MSG119).
    /// </summary>
    [Authorize(Policy = "RetailCustomer")]
    [HttpPost]
    public async Task<IActionResult> PlaceAsync(
        PlaceOrderRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.PlaceAsync(request, cancellationToken);
        return result is { IsSuccess: true, Value.IsDuplicate: false }
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : Respond(result);
    }

    /// <summary>
    /// GET mine — the customer's pre-orders with the refund the Cancel action gives now.
    /// </summary>
    [Authorize(Policy = "RetailCustomer")]
    [HttpGet("mine")]
    public async Task<IActionResult> MineAsync(CancellationToken cancellationToken) =>
        Respond(await service.MineAsync(cancellationToken));

    /// <summary>
    /// POST {orderId}/cancel — cancel while Awaiting Harvest (MSG209 / MSG210, BR-PRE-05).
    /// </summary>
    [Authorize(Policy = "RetailCustomer")]
    [HttpPost("{orderId:long}/cancel")]
    public async Task<IActionResult> CancelAsync(
        long orderId,
        CancelPreOrderRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.CancelAsync(orderId, request, cancellationToken));

    /// <summary>
    /// POST {orderId}/proposal — answer the farm's "deliver later" proposal:
    /// Wait, Partial or Cancel.
    /// </summary>
    [Authorize(Policy = "RetailCustomer")]
    [HttpPost("{orderId:long}/proposal")]
    public async Task<IActionResult> ReplyProposalAsync(
        long orderId,
        PreOrderProposalReplyRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.ReplyProposalAsync(orderId, request, cancellationToken));
}
