using AgriSustain.Application.DTOs.PreOrders;
using AgriSustain.Application.Services.PreOrders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>UC-FAR-05 Manage Pre-Order Campaign (screen 52).</summary>
[Authorize(Policy = "FarmerOfftake")]
[Route("api/farmer/preorder-campaigns")]
public sealed class FarmerPreOrderCampaignsController(FarmerPreOrderCampaignService service) : UseCaseControllerBase
{
    /// <summary>GET options — eligible products and crop seasons with the target each season still accepts.</summary>
    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken cancellationToken) =>
        Respond(await service.OptionsAsync(cancellationToken));

    /// <summary>GET — the farm's campaigns (keyword, status, product, page).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? keyword, [FromQuery] string? status,
        [FromQuery] long? productId, [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        CancellationToken cancellationToken = default) =>
        Respond(await service.ListAsync(new PreOrderCampaignQuery(keyword, status, productId, page, pageSize),
            cancellationToken));

    /// <summary>GET orders — every pre-order of the farm (group, campaign, keyword, page).</summary>
    [HttpGet("orders")]
    public async Task<IActionResult> Orders([FromQuery] string? keyword, [FromQuery] string? group,
        [FromQuery] long? campaignId, [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        CancellationToken cancellationToken = default) =>
        Respond(await service.ListPreOrdersAsync(new FarmerPreOrderQuery(keyword, group, campaignId, page, pageSize),
            cancellationToken));

    /// <summary>GET {id} — one campaign with its pre-orders.</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken cancellationToken) =>
        Respond(await service.GetAsync(id, cancellationToken));

    /// <summary>POST — create a campaign as Draft (MSG196) or open it (MSG197).</summary>
    [HttpPost]
    public async Task<IActionResult> Create(PreOrderCampaignSaveRequest request, CancellationToken cancellationToken) =>
        Respond(await service.SaveAsync(null, request, cancellationToken));

    /// <summary>PUT {id} — edit a campaign (BR-PRE-03).</summary>
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, PreOrderCampaignSaveRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.SaveAsync(id, request, cancellationToken));

    /// <summary>POST {id}/close — stop new pre-orders (MSG207).</summary>
    [HttpPost("{id:long}/close")]
    public async Task<IActionResult> Close(long id, PreOrderCampaignCloseRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.CloseAsync(id, request, cancellationToken));

    /// <summary>POST {id}/reschedule — move the delivery window once (MSG201 / MSG202).</summary>
    [HttpPost("{id:long}/reschedule")]
    public async Task<IActionResult> Reschedule(long id, PreOrderRescheduleRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.RescheduleAsync(id, request, cancellationToken));

    /// <summary>GET {id}/allocation — stock of the season and pre-orders waiting (BR-PRE-04).</summary>
    [HttpGet("{id:long}/allocation")]
    public async Task<IActionResult> Allocation(long id, CancellationToken cancellationToken) =>
        Respond(await service.AllocationPreviewAsync(id, cancellationToken));

    /// <summary>POST {id}/allocate — serve paid pre-orders from the harvest, in payment order (BR-PRE-04).</summary>
    [HttpPost("{id:long}/allocate")]
    public async Task<IActionResult> Allocate(long id, PreOrderAllocateRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.AllocateAsync(id, request, cancellationToken));

    /// <summary>POST {id}/orders/{orderId}/allocate — allocate one pre-order; LastHarvest serves what is left and
    /// refunds the shortfall.</summary>
    [HttpPost("{id:long}/orders/{orderId:long}/allocate")]
    public async Task<IActionResult> AllocateOrder(long id, long orderId, PreOrderAllocateRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.AllocateOrderAsync(id, orderId, request, cancellationToken));

    /// <summary>POST {id}/orders/{orderId}/keep — keep what is in stock for the pre-order (inside the window, no
    /// notice to the customer).</summary>
    [HttpPost("{id:long}/orders/{orderId:long}/keep")]
    public async Task<IActionResult> Keep(long id, long orderId, PreOrderKeepRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.KeepAsync(id, orderId, request, cancellationToken));

    /// <summary>POST {id}/orders/{orderId}/propose — late pre-order: propose a day (≤ Giao đến + 3) to deliver the
    /// whole quantity; the customer chooses within 24 hours.</summary>
    [HttpPost("{id:long}/orders/{orderId:long}/propose")]
    public async Task<IActionResult> Propose(long id, long orderId, PreOrderProposeRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.ProposeAsync(id, orderId, request, cancellationToken));

    /// <summary>POST {id}/release-stock — open the harvest kept for the pre-orders for ordinary sale.</summary>
    [HttpPost("{id:long}/release-stock")]
    public async Task<IActionResult> ReleaseStock(long id, PreOrderReleaseStockRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.ReleaseStockAsync(id, request, cancellationToken));

    /// <summary>POST {id}/cancel — cancel the campaign and refund every paid pre-order in full (MSG204).</summary>
    [HttpPost("{id:long}/cancel")]
    public async Task<IActionResult> Cancel(long id, PreOrderCampaignCancelRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.CancelAsync(id, request, cancellationToken));
}
