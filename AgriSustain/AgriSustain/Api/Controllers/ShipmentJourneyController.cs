using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>Carrier milestones of a farm part, for its buyer and its farm.</summary>
[ApiController]
[Authorize(Roles = "RetailCustomer,WholesaleBuyer,Farmer")]
[Route("api/seller-orders/{sellerOrderId:long}/journey")]
public sealed class ShipmentJourneyController(ShipmentJourneyService service, ICurrentActor actor) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(long sellerOrderId, CancellationToken cancellationToken) =>
        ApiResults.From(await service.GetAsync(actor.UserId, sellerOrderId, cancellationToken), HttpContext);
}
