using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>
/// UC-RC-04: the retail customer cancels a farm part of an order (or the whole unpaid order), or asks the farm to
/// cancel it once the farm has confirmed.
/// </summary>
[Authorize(Roles = "RetailCustomer")]
[Route("api/orders/seller-orders")]
public sealed class RetailOrderCancelController(OrderFulfillmentService service, ICurrentActor actor)
    : FeatureControllerBase
{
    [HttpPost("{sellerOrderId:long}/cancel")]
    public async Task<IActionResult> Cancel(long sellerOrderId, [FromBody] BuyerCancelRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.BuyerCancelAsync(actor.UserId, sellerOrderId, request, cancellationToken));

    /// <summary>Corrects the recipient of the whole order this farm part belongs to.</summary>
    [HttpPut("{sellerOrderId:long}/recipient")]
    public async Task<IActionResult> UpdateRecipient(long sellerOrderId, [FromBody] UpdateRecipientRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.UpdateRecipientAsync(actor.UserId, sellerOrderId, request, cancellationToken));
}

/// <summary>UC-FAR-06: the farm approves or declines a customer cancel request.</summary>
[Authorize(Roles = "Farmer")]
[Route("api/farmer/orders")]
public sealed class FarmerCancelRequestController(OrderFulfillmentService service, ICurrentActor actor)
    : FeatureControllerBase
{
    [HttpPost("{id:long}/cancel-request")]
    public async Task<IActionResult> Decide(long id, [FromBody] CancelRequestDecision decision,
        CancellationToken cancellationToken) =>
        Respond(await service.RespondCancelRequestAsync(actor.UserId, id, decision, cancellationToken));
}
