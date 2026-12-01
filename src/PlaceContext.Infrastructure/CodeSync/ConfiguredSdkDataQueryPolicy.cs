using Microsoft.Extensions.Options;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.SavedQueries;

namespace PlaceContext.Infrastructure.CodeSync;

public sealed class ConfiguredSdkDataQueryPolicy(IOptionsMonitor<SdkDataQueryOptions> options) : ISdkDataQueryPolicy
{
	public bool HasGrant(Guid projectId, string package, string function)
		=> options.CurrentValue.Grants.Any(grant => Matches(grant, projectId, package, function));

	public bool Allows(SavedQueryRecord query, SdkDataInvocation invocation)
	{
		var digest = SdkDataQueryGrant.Fingerprint(query.Sql);
		return options.CurrentValue.Grants.Any(grant => Matches(grant, query.ProjectId, invocation.Package, invocation.Function)
			&& grant.SavedQueryId == query.Id && string.Equals(grant.SqlSha256, digest, StringComparison.OrdinalIgnoreCase));
	}

	private static bool Matches(SdkDataQueryGrant grant, Guid projectId, string package, string function)
		=> grant.ProjectId == projectId && grant.Package == package && grant.Function == function
			&& grant.SavedQueryId != Guid.Empty && grant.SqlSha256 is { Length: 64 };
}
