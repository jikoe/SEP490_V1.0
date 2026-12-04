using AgriSustain.Application.Common;
using AgriSustain.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace AgriSustain.Api.Controllers;

[Authorize(Roles = "Farmer,WholesaleBuyer")]
[Route("api/offtake/termination/{id:long}/evidence")]
public sealed class OfftakeTerminationEvidenceController(OfftakeTerminationEvidenceService service)
    : FeatureControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Read(long id, CancellationToken ct) =>
        Respond(await service.ReadAsync(id, ct));

    [HttpPost]
    public async Task<IActionResult> Submit(
        long id, TerminationEvidenceInput request, CancellationToken ct
    ) => Respond(await service.SaveAsync(id, request, false, ct));

    [HttpGet("{entryId:long}")]
    public async Task<IActionResult> Download(long id, long entryId, CancellationToken ct)
    {
        var path = await service.FileAsync(id, entryId, ct);
        if (path is null)
        {
            return NotFound(new ProblemDetails { Title = OfftakeReviewMessages.MissingEvidence });
        }

        var contentType = new FileExtensionContentTypeProvider().TryGetContentType(path, out var type)
            ? type : "application/octet-stream";
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return PhysicalFile(path, contentType, Path.GetFileName(path));
    }
}
