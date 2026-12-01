using PlaceContext.Application.SavedQueries;

namespace PlaceContext.Application.CodeSync;

public interface ISdkDataQueryPolicy
{
	bool HasGrant(Guid projectId, string package, string function);
	bool Allows(SavedQueryRecord query, SdkDataInvocation invocation);
}
