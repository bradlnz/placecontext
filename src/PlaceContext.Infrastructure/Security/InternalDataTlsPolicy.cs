using Npgsql;
using StackExchange.Redis;

namespace PlaceContext.Infrastructure.Security;

/// <summary>Opt-in transport requirements for platform and project PostgreSQL, Redis and artifact storage.</summary>
public sealed class InternalDataTlsPolicy(bool required)
{
	public const string ConfigurationKey = "PlaceContext:InternalDataTls:Required";

	public bool Required { get; } = required;

	public void ValidatePostgres(string connectionString, string setting)
	{
		if (!Required)
			return;

		NpgsqlConnectionStringBuilder options;
		try
		{
			options = new NpgsqlConnectionStringBuilder(connectionString);
		}
		catch (Exception ex) when (ex is ArgumentException or FormatException)
		{
			throw new InvalidOperationException($"Internal data TLS: {setting} is not a valid PostgreSQL connection string.");
		}

		if (string.IsNullOrWhiteSpace(options.Host)
			|| options.Host.Split(',').Any(host => host.Trim() is "" || host.TrimStart().StartsWith('/') || host.TrimStart().StartsWith('@'))
			|| options.SslMode != SslMode.VerifyFull
			|| options.GssEncryptionMode != GssEncryptionMode.Disable)
		{
			throw new InvalidOperationException(
				$"Internal data TLS: {setting} requires a TCP host, SSL Mode=VerifyFull and GSS Encryption Mode=Disable.");
		}

		if (options.TryGetValue("Trust Server Certificate", out var trust) && trust is true)
			throw new InvalidOperationException($"Internal data TLS: {setting} cannot trust unverified server certificates.");
	}

	public void ValidateRedis(string? connectionString)
	{
		if (!Required || string.IsNullOrWhiteSpace(connectionString))
			return;

		ConfigurationOptions options;
		try
		{
			options = ConfigurationOptions.Parse(connectionString);
		}
		catch (Exception ex) when (ex is ArgumentException or FormatException)
		{
			throw new InvalidOperationException("Internal data TLS: PlaceContext:Redis:ConnectionString is not valid.");
		}

		if (!options.Ssl)
			throw new InvalidOperationException("Internal data TLS: PlaceContext:Redis:ConnectionString requires ssl=true.");
	}

	public void ValidateObjectStore(string? endpoint)
	{
		if (!Required || string.IsNullOrWhiteSpace(endpoint))
			return;

		if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
			|| uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
		{
			throw new InvalidOperationException("Internal data TLS: PlaceContext:ObjectStore:Endpoint must be an HTTPS URL without credentials.");
		}
	}
}
