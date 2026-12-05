using Amazon.Runtime;

namespace PlaceContext.Infrastructure.Security;

/// <summary>Shares one certificate-validating HTTP client for the strict object-store transport.</summary>
internal sealed class HttpsOnlyS3ClientFactory : HttpClientFactory
{
	internal static HttpsOnlyS3ClientFactory Instance { get; } = new();

	private readonly HttpClient _client = new(HttpsOnlyHandler.Create());

	public override HttpClient CreateHttpClient(IClientConfig clientConfig) => _client;

	public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

	public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;
}
