namespace PlaceContext.Infrastructure.Security;

/// <summary>Prevents client libraries from sending a retry or redirect over plaintext.</summary>
internal sealed class HttpsOnlyHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
	internal static HttpMessageHandler Create() => new HttpsOnlyHandler(new SocketsHttpHandler
	{
		AllowAutoRedirect = false,
		PooledConnectionLifetime = TimeSpan.FromMinutes(5)
	});

	protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		EnsureHttps(request);
		return base.Send(request, cancellationToken);
	}

	protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		EnsureHttps(request);
		return base.SendAsync(request, cancellationToken);
	}

	private static void EnsureHttps(HttpRequestMessage request)
	{
		if (request.RequestUri?.Scheme != Uri.UriSchemeHttps)
			throw new HttpRequestException("Internal data TLS: refusing a non-HTTPS object store request.");
	}
}
