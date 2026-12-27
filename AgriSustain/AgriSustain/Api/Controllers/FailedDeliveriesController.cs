using AgriSustain.Application.DTOs.Orders;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services;
using AgriSustain.Application.Services.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>Customer Support: orders whose delivery failed, correcting the recipient and asking for a new attempt.</summary>
[Authorize(Roles = "CustomerSupport,Customer Support")]
[Route("api/support/failed-deliveries")]
public sealed class FailedDeliveriesController(OrderFulfillmentService service, ShipmentJourneyService journeys,
    ICurrentActor actor) : FeatureControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] FailedDeliveryQuery query, CancellationToken cancellationToken) =>
        Respond(await service.GetFailedDeliveriesAsync(query, cancellationToken));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken cancellationToken) =>
        Respond(await service.GetFailedDeliveryAsync(id, cancellationToken));

    [HttpGet("{id:long}/journey")]
    public async Task<IActionResult> Journey(long id, CancellationToken cancellationToken) =>
        ApiResults.From(await journeys.GetForSupportAsync(id, cancellationToken), HttpContext);

    [HttpPost("{id:long}/redelivery")]
    public async Task<IActionResult> Redeliver(long id, [FromBody] RedeliveryRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.RequestRedeliveryAsync(actor.UserId, id, request, cancellationToken));
}
