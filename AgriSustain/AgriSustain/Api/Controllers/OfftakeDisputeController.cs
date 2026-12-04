using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace AgriSustain.Api.Controllers;

/// <summary>UC-CS-03 Resolve Offtake Delivery Dispute (Customer Support).</summary>
[Authorize(Roles = "CustomerSupport,Customer Support,DisputeOfficer")]
[Route("api/support/offtake-disputes")]
public sealed class OfftakeDisputeController(OfftakeDisputeService service) : FeatureControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] OfftakeDisputeQuery query, CancellationToken ct) =>
        Respond(await service.ListAsync(query, ct));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct) =>
        Respond(await service.DetailAsync(id, ct));

    [HttpPost("{id:long}/evidence-requests")]
    public async Task<IActionResult> RequestEvidence(long id, OfftakeDisputeEvidenceRequestInput request,
        CancellationToken ct) => Respond(await service.RequestEvidenceAsync(id, request, ct));

    [HttpPost("{id:long}/decision")]
    public async Task<IActionResult> Decide(long id, OfftakeDisputeDecisionInput request, CancellationToken ct) =>
        Respond(await service.DecideAsync(id, request, ct));

    [HttpGet("{id:long}/evidence/{evidenceId:long}")]
    public async Task<IActionResult> Evidence(long id, long evidenceId, CancellationToken ct)
    {
        var path = await service.EvidencePathAsync(id, evidenceId, ct);
        if (path is null)
            return NotFound(new ProblemDetails { Title = OfftakeReviewMessages.MissingEvidence });
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        var contentType = new FileExtensionContentTypeProvider().TryGetContentType(path, out var type)
            ? type : "application/octet-stream";
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}

/// <summary>UC-WB-07 / UC-FAR-08: the contract parties add explanations and evidence to the shared ticket.</summary>
[Authorize(Roles = "Farmer,WholesaleBuyer")]
[Route("api/offtake/disputes")]
public sealed class OfftakeDisputePartyController(OfftakeDisputeService service) : FeatureControllerBase
{
    [HttpPost("{id:long}/evidence")]
    public async Task<IActionResult> Submit(long id, OfftakeDisputePartyEvidenceInput request, CancellationToken ct) =>
        Respond(await service.SubmitPartyEvidenceAsync(id, request, ct));
}
