using System.Text.Json;
using PlaceContext.Application.ProjectData;

namespace PlaceContext.Application.CodeSync;

public interface ISdkProjectDataReader
{
	Task<ProjectQueryResult> QueryManagedAsync(Guid projectId, string sql,
		IReadOnlyDictionary<string, JsonElement> parameters, CancellationToken ct);
}

/// <summary>The managed database could not run the approved query. Redact driver-specific details at the API boundary.</summary>
public sealed class SdkProjectDataQueryException(Exception inner) : Exception("The approved SDK data query failed.", inner);
