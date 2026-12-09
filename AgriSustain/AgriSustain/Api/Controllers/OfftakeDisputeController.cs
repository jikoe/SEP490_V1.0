using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>UC-WB-07: the contract parties exchange messages and evidence on the shared DSP ticket.</summary>
[Authorize(Roles = "Farmer,WholesaleBuyer")]
[Route("api/offtake/disputes")]
public sealed class OfftakeDisputePartyController(OfftakeDisputeService service) : FeatureControllerBase
{
    [HttpPost("referrals")]
    public async Task<IActionResult> Refer(OfftakeDisputeReferral request, CancellationToken ct) =>
        Respond(await service.ReferAsync(request, ct));

    [HttpPost("{id:long}/evidence")]
    public async Task<IActionResult> Submit(long id, OfftakeDisputePartyEvidenceInput request, CancellationToken ct) =>
        Respond(await service.SubmitPartyEvidenceAsync(id, request, ct));
}
