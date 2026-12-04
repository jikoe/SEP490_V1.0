using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

public sealed class OfftakeScheduleController(OfftakeScheduleService service) : FeatureControllerBase
{
    [Authorize(Roles = "Farmer")]
    [HttpGet("api/farmer/offtake-contracts/{id:long}/schedule-proposals")]
    public async Task<IActionResult> FarmerList(long id, CancellationToken ct) =>
        Respond(await service.ListAsync(id, false, ct));

    [Authorize(Roles = "WholesaleBuyer")]
    [HttpGet("api/b2b/contracts/{id:long}/schedule-proposals")]
    public async Task<IActionResult> BuyerList(long id, CancellationToken ct) =>
        Respond(await service.ListAsync(id, true, ct));

    [Authorize(Roles = "WholesaleBuyer")]
    [HttpPost("api/b2b/contracts/{id:long}/schedule-proposals/{requestId:long}/decision")]
    public async Task<IActionResult> Decide(
        long id, long requestId, OfftakeScheduleDecision input, CancellationToken ct
    ) => Respond(await service.DecideAsync(id, requestId, input, ct));

    [Authorize(Roles = "WholesaleBuyer")]
    [HttpPost("api/b2b/contracts/{id:long}/farmer-deposit/return")]
    public async Task<IActionResult> ReturnDeposit(
        long id, OfftakeDepositReturn input, CancellationToken ct
    ) => Respond(await service.ReturnDepositAsync(id, input, ct));
}
