using Microsoft.AspNetCore.Connections.Features;
using System.Security.Authentication;
using PlaceContext.Infrastructure.Security;

namespace PlaceContext.Host.Startup;

/// <summary>Enforces actual transport TLS independently of forwarded headers or URL scheme overrides.</summary>
internal static class InternalHttpsListener
{
	internal static bool Configure(WebApplicationBuilder builder, string? bindUrls)
	{
		if (!builder.Configuration.GetValue<bool>(InternalHttpTransport.RequiredKey))
			return false;

		if (!ValidBindings(bindUrls) || builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren()
			.Any(endpoint => !ValidBindings(endpoint["Url"])))
			throw new InvalidOperationException("Internal HTTP TLS requires HTTPS-only ASPNETCORE_URLS bindings.");

		var certificate = builder.Configuration["Kestrel:Certificates:Default:Path"];
		var key = builder.Configuration["Kestrel:Certificates:Default:KeyPath"];
		if (!File.Exists(certificate) || !File.Exists(key))
			throw new InvalidOperationException("Internal HTTP TLS requires a mounted PEM certificate and private key in Kestrel:Certificates:Default.");

		builder.WebHost.ConfigureKestrel(options => options.ConfigureHttpsDefaults(https =>
			https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13));
		return true;
	}

	internal static bool ValidBindings(string? urls)
		=> !string.IsNullOrWhiteSpace(urls)
			&& urls.Split(';', StringSplitOptions.TrimEntries).All(
				url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

	internal static async Task RequireTlsAsync(HttpContext context, RequestDelegate next)
	{
		if (context.Features.Get<ITlsHandshakeFeature>() is null)
		{
			context.Response.StatusCode = StatusCodes.Status400BadRequest;
			return;
		}

		await next(context);
	}
}
