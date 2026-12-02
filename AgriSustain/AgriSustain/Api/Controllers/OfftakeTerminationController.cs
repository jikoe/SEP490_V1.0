using AgriSustain.Application.DTOs.Offtake;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

public sealed class OfftakeTerminationController(OfftakeTerminationService service) : ApiControllerBase
{
    [Authorize(Policy = "WholesaleBuyer")]
    [HttpPost("api/b2b/contracts/{id:long}/termination-requests")]
    public async Task<IActionResult> Buyer(long id, TerminationCommand input, CancellationToken ct) =>
        ToActionResult(await service.ApplyAsync(id, false, input, ct));

    [Authorize(Roles = "Farmer")]
    [HttpPost("api/farmer/offtake-contracts/{id:long}/termination-requests")]
    public async Task<IActionResult> Farmer(long id, TerminationCommand input, CancellationToken ct) =>
        ToActionResult(await service.ApplyAsync(id, true, input, ct));
}
