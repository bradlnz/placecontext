using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Host.Api;
using PlaceContext.Host.Auth;

namespace PlaceContext.Host.Controllers.Api;
[ApiController]
[Route("api/v1/projects/{projectId:guid}/sdk/{operation}")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = Permission.JobsRun)]
public sealed class SdkWorkerController(IDispatcher dispatcher) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> Execute(Guid projectId, string operation, SdkWorkerRequest request)
    {
        try
        {
            var result = await dispatcher.Send(new SdkWorkerCommand(projectId, operation, request.Package, request.Id, request.Lease, request.Output, request.Error), HttpContext.RequestAborted);
            return result.Accepted ? Ok(result) : Conflict(new { error = "Invocation cancelled, expired, or owned by another worker." });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
