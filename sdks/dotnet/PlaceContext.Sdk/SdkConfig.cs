namespace PlaceContext.Sdk;

public sealed record SdkConfig(string Endpoint, Guid ProjectId, string ApiKey)
{
    internal void Validate()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new ArgumentException("SDK configuration requires an HTTP(S) endpoint, project ID and API key; the endpoint cannot contain credentials, query or fragment.");
        }
    }
}
