using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using PlaceContext.Host.Startup;
using PlaceContext.Infrastructure.Security;

namespace PlaceContext.Host.Tests;

public sealed class InternalHttpsListenerTests
{
	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("http://0.0.0.0:7700")]
	[InlineData("https://+:7700; http://127.0.0.1:7701")]
	public void Requires_explicit_https_only_bindings(string? urls)
		=> Assert.False(InternalHttpsListener.ValidBindings(urls));

	[Theory]
	[InlineData("https://+:7700")]
	[InlineData("https://127.0.0.1:7700; https://localhost:7701")]
	public void Accepts_https_bindings(string urls)
		=> Assert.True(InternalHttpsListener.ValidBindings(urls));

	[Fact]
	public void Strict_startup_requires_explicit_certificate_material()
	{
		var builder = WebApplication.CreateBuilder();
		builder.Configuration[InternalHttpTransport.RequiredKey] = "true";

		var error = Assert.Throws<InvalidOperationException>(() =>
			InternalHttpsListener.Configure(builder, "https://+:7700"));
		Assert.Contains("mounted PEM certificate", error.Message);
	}

	[Fact]
	public void Additional_plaintext_endpoint_is_not_allowed()
	{
		var builder = WebApplication.CreateBuilder();
		builder.Configuration[InternalHttpTransport.RequiredKey] = "true";
		builder.Configuration["Kestrel:Endpoints:Plaintext:Url"] = "http://127.0.0.1:7701";

		var error = Assert.Throws<InvalidOperationException>(() =>
			InternalHttpsListener.Configure(builder, "https://+:7700"));
		Assert.Contains("HTTPS-only", error.Message);
	}

	[Fact]
	public void Production_rejects_plaintext_even_when_the_evaluation_flag_is_false()
	{
		var builder = WebApplication.CreateBuilder();
		builder.Configuration[InternalTransportRequirements.DeploymentProfileKey] = "production";
		builder.Configuration[InternalHttpTransport.RequiredKey] = "false";

		var error = Assert.Throws<InvalidOperationException>(() =>
			InternalHttpsListener.Configure(builder, "http://+:7700"));
		Assert.Contains("HTTPS-only", error.Message);
	}

	[Fact]
	public async Task Forwarded_scheme_cannot_replace_a_tls_handshake()
	{
		var context = new DefaultHttpContext();
		context.Request.Scheme = "https";
		context.Request.Headers["X-Forwarded-Proto"] = "https";
		var reachedApplication = false;

		await InternalHttpsListener.RequireTlsAsync(context, _ =>
		{
			reachedApplication = true;
			return Task.CompletedTask;
		});

		Assert.False(reachedApplication);
		Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
	}
}
