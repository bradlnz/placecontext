namespace PlaceContext.Application.CodeSync;

public sealed record SdkDataInvocation(string Package, string Function, Guid InitiatingUserId);

public interface ISdkInvocationDataAccess
{
	Task<SdkDataInvocation?> FindAuthorizedAsync(Guid projectId, Guid invocationId, Guid lease, CancellationToken ct);
}
