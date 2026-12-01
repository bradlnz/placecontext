using System.Text.Json;
using System.Text.RegularExpressions;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.ProjectData;
using PlaceContext.Application.SavedQueries;

namespace PlaceContext.Application.CodeSync;

public sealed class QuerySdkDataHandler(ISdkInvocationDataAccess access, ISavedQueryStore queries,
	ISdkProjectDataReader reader, ISdkDataQueryPolicy policy, IPermissionService permissions)
	: ICommandHandler<QuerySdkDataCommand, ProjectQueryResult>
{
	private static readonly Regex ParameterName = new(@"\A[A-Za-z_][A-Za-z0-9_]{0,62}\z", RegexOptions.CultureInvariant);

	public async Task<ProjectQueryResult> HandleAsync(QuerySdkDataCommand command, CancellationToken ct = default)
	{
		if (command.ProjectId == Guid.Empty || command.Id == Guid.Empty || command.Lease == Guid.Empty
			|| string.IsNullOrWhiteSpace(command.QueryName) || command.QueryName.Length > 200)
		{
			throw new ArgumentException("An invocation, lease and saved query name are required.");
		}
		var parameters = command.Parameters ?? new Dictionary<string, JsonElement>();
		if (parameters.Count > 32 || parameters.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != parameters.Count
			|| parameters.Any(x => !ParameterName.IsMatch(x.Key) || !IsScalar(x.Value)))
		{
			throw new ArgumentException("Supply at most 32 uniquely named scalar SQL parameters.");
		}
		if (!await permissions.HasAsync(Permission.JobsRun, ct))
		{
			throw new UnauthorizedAccessException();
		}
		var invocation = await access.FindAuthorizedAsync(command.ProjectId, command.Id, command.Lease, ct)
			?? throw new UnauthorizedAccessException();
		if (!policy.HasGrant(command.ProjectId, invocation.Package, invocation.Function))
		{
			throw new UnauthorizedAccessException();
		}
		var query = await queries.FindByNameAsync(command.ProjectId, command.QueryName, ct);
		if (query is null || query.ProjectId != command.ProjectId || !policy.Allows(query, invocation))
		{
			throw new UnauthorizedAccessException();
		}

		var result = await reader.QueryManagedAsync(command.ProjectId, query.Sql, parameters, ct);
		// Withhold results if the invocation was completed/cancelled or the caller was revoked while the query ran.
		if (await access.FindAuthorizedAsync(command.ProjectId, command.Id, command.Lease, ct) != invocation
			|| !policy.Allows(query, invocation))
		{
			throw new UnauthorizedAccessException();
		}
		return result;
	}

	private static bool IsScalar(JsonElement value) => value.ValueKind switch
	{
		JsonValueKind.String => (value.GetString()?.Length ?? 0) <= 4096,
		JsonValueKind.Number => value.TryGetDecimal(out _),
		JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
		_ => false,
	};
}
