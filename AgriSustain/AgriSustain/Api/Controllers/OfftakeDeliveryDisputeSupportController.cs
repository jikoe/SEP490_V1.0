using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace AgriSustain.Api.Controllers;

[Authorize(Roles = "CustomerSupport,Customer Support,DisputeOfficer")]
[Route("api/support/offtake-delivery-disputes")]
public sealed class OfftakeDeliveryDisputeSupportController(OfftakeDeliveryDisputeSupportService service)
    : FeatureControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] OfftakeDeliveryDisputeQuery query, CancellationToken ct) =>
        Respond(await service.ListAsync(query, ct));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct) =>
        Respond(await service.DetailAsync(id, ct));

    [HttpPost("{id:long}/take")]
    public async Task<IActionResult> Take(long id, CancellationToken ct) => Respond(await service.TakeAsync(id, ct));

    [HttpPost("{id:long}/evidence-requests")]
    public async Task<IActionResult> RequestEvidence(long id, OfftakeDeliveryEvidenceRequest input, CancellationToken ct) =>
        Respond(await service.RequestEvidenceAsync(id, input, ct));

    [HttpPost("{id:long}/review-note")]
    public async Task<IActionResult> Defer(long id, OfftakeDeliveryReviewNote input, CancellationToken ct) =>
        Respond(await service.DeferAsync(id, input, ct));

    [HttpPost("{id:long}/decision")]
    public async Task<IActionResult> Decide(long id, OfftakeDeliveryDecision input, CancellationToken ct) =>
        Respond(await service.DecideAsync(id, input, ct));

    [HttpGet("{id:long}/evidence/{evidenceId:long}")]
    public async Task<IActionResult> Evidence(long id, long evidenceId, CancellationToken ct)
    {
        var path = await service.EvidencePathAsync(id, evidenceId, ct);
        if (path is null) return NotFound(new { message = OfftakeDisputeMessages.NotFound });
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        var contentType = new FileExtensionContentTypeProvider().TryGetContentType(path, out var type)
            ? type : "application/octet-stream";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}
