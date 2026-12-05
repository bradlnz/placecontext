using Microsoft.Extensions.Configuration;

namespace PlaceContext.Infrastructure.Security;

/// <summary>Production transport requirements cannot be disabled by evaluation settings.</summary>
public static class InternalTransportRequirements
{
	public const string DeploymentProfileKey = "PlaceContext:DeploymentProfile";

	public static bool RequireHttpTls(IConfiguration configuration)
		=> IsProduction(configuration) || configuration.GetValue<bool>(InternalHttpTransport.RequiredKey);

	public static bool RequireDataTls(IConfiguration configuration)
		=> IsProduction(configuration) || configuration.GetValue<bool>(InternalDataTlsPolicy.ConfigurationKey);

	private static bool IsProduction(IConfiguration configuration)
		=> string.Equals(configuration[DeploymentProfileKey], "production", StringComparison.OrdinalIgnoreCase)
			|| configuration.GetValue<bool>("PlaceContext:SaaS:ManagedHosting");
}
