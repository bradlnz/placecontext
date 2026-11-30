using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Host.Api;
using PlaceContext.Host.Auth;

namespace PlaceContext.Host.Controllers.Api;
[ApiController]
[Route("api/v1/projects/{projectId:guid}/code")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = Permission.JobsRun)]
public sealed class CodeRunsController(IDispatcher dispatcher) : ControllerBase
{
    [HttpPost("invoke")]
    [RequestSizeLimit(2_000_000)]
    public Task<IActionResult> Invoke(Guid projectId, InvokeCodePathRequest request) => Execute(new InvokeCodePathCommand(projectId, request.Package, request.Path, request.Input));
    [HttpPost("cancel")]
    public Task<IActionResult> Cancel(Guid projectId, CodeRunReference request) => Execute(new CodeRunCommand(projectId, "cancel", request));
    [HttpPost("status")]
    public Task<IActionResult> Status(Guid projectId, CodeRunReference request) => Execute(new CodeRunCommand(projectId, "status", request));
    private async Task<IActionResult> Execute(ICommand<CodeRunReference> command)
    {
        try
        {
            return Ok(await dispatcher.Send(command, HttpContext.RequestAborted));
        }
        catch (CodeSyncConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
