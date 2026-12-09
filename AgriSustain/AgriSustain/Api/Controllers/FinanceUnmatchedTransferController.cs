using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Refunds;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

/// <summary>GBR-37 case D: bank credits that name no order, linked to a retail order by Finance Staff.</summary>
[Authorize(Roles = "FinanceStaff,Finance Staff")]
[Route("api/finance/unmatched-transfers")]
public sealed class FinanceUnmatchedTransferController(UnmatchedTransferService service, ICurrentActor actor)
    : FeatureControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page, CancellationToken ct) =>
        Respond(await service.ListAsync(actor.UserId, page, ct));

    [HttpPost("{id:long}/assign")]
    public async Task<IActionResult> Assign(long id, AssignUnmatchedTransferRequest request, CancellationToken ct) =>
        Respond(await service.AssignAsync(actor.UserId, id, request, ct));
}
