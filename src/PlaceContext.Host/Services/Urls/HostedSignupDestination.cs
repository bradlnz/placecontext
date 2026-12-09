namespace PlaceContext.Host.Tenancy;

/// <summary>Operator-configured browser entry point; signup data never crosses the app.</summary>
public sealed record HostedSignupDestination(Uri? Url, string? EntryHost)
{
	public const string ConfigurationKey = "PLACECONTEXT_SIGNUP_SERVICE_URL";

	public static HostedSignupDestination FromConfiguration(IConfiguration configuration)
	{
		var value = configuration[ConfigurationKey];
		if (string.IsNullOrEmpty(value))
		{
			return new(null, null);
		}

		var origin = ManagedSignupUrls.PublicOrigin(configuration);
		if (origin is null
			|| !Uri.TryCreate(value, UriKind.Absolute, out var url)
			|| url.Scheme != Uri.UriSchemeHttps
			|| url.HostNameType != UriHostNameType.Dns
			|| url.IsLoopback
			|| !string.IsNullOrEmpty(url.UserInfo)
			|| !string.IsNullOrEmpty(url.Query)
			|| !string.IsNullOrEmpty(url.Fragment)
			|| string.Equals(origin.IdnHost.TrimEnd('.'), url.IdnHost.TrimEnd('.'),
				StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException(
				$"{ConfigurationKey} requires a canonical public origin and a separate HTTPS signup URL without credentials, query or fragment.");
		}

		return new(url, origin.Host);
	}
}
