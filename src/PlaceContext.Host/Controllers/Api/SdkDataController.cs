using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Features;
using PlaceContext.Host.Auth;

namespace PlaceContext.Host.Controllers.Api;

[ApiController]
[Route("api/v1/projects/{projectId:guid}/sdk/data")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = Permission.JobsRun)]
[Authorize(Policy = Permission.DataRead)]
public sealed class SdkDataController(IDispatcher dispatcher) : ControllerBase
{
	/// <summary>Deployment operators can review query bindings without retrieving SQL or rows.</summary>
	[HttpGet("saved-query-revisions")]
	[Authorize(Policy = Permission.JobsEdit)]
	public async Task<IActionResult> SavedQueryRevisions(Guid projectId)
	{
		var items = await dispatcher.Query(new ListSavedQueriesQuery(projectId), HttpContext.RequestAborted);
		return Ok(items.Select(query => new SdkSavedQueryRevision(query.Id, query.Name, SdkDataQueryGrant.Fingerprint(query.Sql))).ToArray());
	}

	[HttpPost("query")]
	[RequestSizeLimit(32_000)]
	public async Task<IActionResult> Query(Guid projectId, SdkDataRequest request)
	{
		try
		{
			var result = await dispatcher.Send(new QuerySdkDataCommand(projectId, request.Id, request.Lease,
				request.QueryName, request.Parameters), HttpContext.RequestAborted);
			return Ok(result);
		}
		catch (ArgumentException ex)
		{
			return BadRequest(new { error = ex.Message });
		}
		catch (UnauthorizedAccessException)
		{
			return Forbid(ApiKeyAuthenticationHandler.SchemeName);
		}
		catch (SdkProjectDataQueryException)
		{
			return UnprocessableEntity(new { error = "The approved SDK data query failed." });
		}
	}
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SdkDataRequest(Guid Id, Guid Lease, string QueryName, IReadOnlyDictionary<string, JsonElement>? Parameters);

public sealed record SdkSavedQueryRevision(Guid Id, string Name, string SqlSha256);
