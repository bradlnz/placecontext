using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Host.Api;
using PlaceContext.Host.Auth;

namespace PlaceContext.Host.Controllers.Api;
[ApiController]
[Route("api/v1/projects/{projectId:guid}/code/sync")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
[Authorize(Policy = Permission.JobsEdit)]
[Authorize(Policy = Permission.ChainsManage)]
[Authorize(Policy = Permission.ProjectsView)]
public sealed class CodeSyncController(IDispatcher dispatcher) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(2_000_000)]
    public async Task<ActionResult<CodeSyncResult>> Sync(Guid projectId, SyncCodeRequest request, [FromQuery] bool overwrite = false)
    {
        try
        {
			var manifest = new CodeManifest(request.Version, request.Package, request.Jobs, request.Workflows, request.Queues, request.Agents);
            return Ok(await dispatcher.Send(new SyncCodeCommand(projectId, manifest, overwrite), HttpContext.RequestAborted));
        }
        catch (CodeSyncConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Project not found." });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
