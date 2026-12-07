using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSustain.Api.Controllers;

public sealed class OfftakeDepositRefundController(OfftakeDepositRefundService service)
    : FeatureControllerBase
{
    [HttpGet("api/finance/offtake-refunds")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> FinanceList(string? keyword, string? status, int page = 1,
        CancellationToken ct = default) =>
        Respond(await service.ListAsync("FinanceStaff", keyword, status, page, ct));

    [HttpGet("api/finance/offtake-refunds/unapplied")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> Unapplied(CancellationToken ct) =>
        Respond(await service.UnappliedAsync(ct));

    [HttpPost("api/finance/offtake-refunds/unapplied/{id:long}/confirm")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> ConfirmUnapplied(
        long id, OfftakeRefundCreditInput input, CancellationToken ct
    ) => Respond(await service.ConfirmUnappliedAsync(id, input.Note, ct));

    [HttpGet("api/finance/offtake-refunds/{id:long}")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> Detail(long id, CancellationToken ct) =>
        Respond(await service.DetailAsync(id, ct));

    [HttpPost("api/finance/offtake-refunds/{id:long}/qr")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> Open(long id, CancellationToken ct) =>
        Respond(await service.OpenQrAsync(id, ct));

    [HttpPost("api/finance/offtake-refunds/{id:long}/check")]
    [Authorize(Roles = "FinanceStaff")]
    public async Task<IActionResult> Check(long id, CancellationToken ct) =>
        Respond(await service.CheckAsync(id, ct));

    [HttpGet("api/b2b/offtake-refunds")]
    [Authorize(Roles = "WholesaleBuyer")]
    public async Task<IActionResult> BuyerList(string? keyword, long? contractId, int page = 1,
        CancellationToken ct = default) =>
        Respond(await service.ListAsync("WholesaleBuyer", keyword, null, page, ct, contractId));

    /// <summary>UC-FIN-10: deposit payouts the Farmer receives after the buyer terminated an Active contract.</summary>
    [HttpGet("api/farmer/offtake-deposit-payouts")]
    [Authorize(Roles = "Farmer")]
    public async Task<IActionResult> FarmerList(string? keyword, long? contractId, int page = 1,
        CancellationToken ct = default) =>
        Respond(await service.ListAsync("Farmer", keyword, null, page, ct, contractId));

    [HttpPost("api/farmer/offtake-deposit-payouts/{id:long}/confirm-account")]
    [Authorize(Roles = "Farmer")]
    public async Task<IActionResult> FarmerConfirmAccount(long id, CancellationToken ct) =>
        Respond(await service.ConfirmAccountAsync(id, ct));

    [HttpPost("api/b2b/offtake-refunds/{id:long}/confirm-account")]
    [Authorize(Roles = "WholesaleBuyer")]
    public async Task<IActionResult> ConfirmAccount(long id, CancellationToken ct) =>
        Respond(await service.ConfirmAccountAsync(id, ct));
}

public sealed record OfftakeRefundCreditInput(string? Note);
