using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using PlaceContext.Host.Tenancy;

namespace PlaceContext.Host.Tests;

public sealed class HostedSignupMiddlewareTests
{
	private static HostedSignupDestination Destination(string? value = "https://signup.example.test/start")
		=> HostedSignupDestination.FromConfiguration(new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["PlaceContext:PublicBaseUrl"] = "https://placecontext.io",
				[HostedSignupDestination.ConfigurationKey] = value
			}).Build());

	[Theory]
	[InlineData("http://signup.example.test/start")]
	[InlineData("https://placecontext.io/signup")]
	[InlineData("https://placecontext.io./signup")]
	[InlineData("https://user@signup.example.test/start")]
	[InlineData("https://signup.example.test/start?token=value")]
	[InlineData("https://signup.example.test/start#secret")]
	public void Invalid_configuration_fails_at_startup(string url)
		=> Assert.Throws<InvalidOperationException>(() => Destination(url));

	[Theory]
	[InlineData("/signup")]
	[InlineData("/SIGNUP/")]
	public async Task Fresh_navigation_redirects_without_forwarding_query(string path)
	{
		var context = Request("GET", path);
		context.Request.QueryString = new QueryString("?returnUrl=https%3A%2F%2Fexample.test&plan=standard");
		await new HostedSignupMiddleware(UnexpectedNext, Destination()).InvokeAsync(context);
		Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
		Assert.Equal("https://signup.example.test/start", context.Response.Headers.Location.ToString());
		Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
		Assert.Equal("no-referrer", context.Response.Headers["Referrer-Policy"].ToString());
	}

	[Theory]
	[InlineData("POST", "/auth/signup", "placecontext.io", "")]
	[InlineData("POST", "/AUTH/SIGNUP/VERIFY/", "placecontext.io", "")]
	[InlineData("GET", "/auth/signup/complete", "acme.placecontext.io", "?code=old")]
	[InlineData("GET", "/signup", "placecontext.io", "?verify=old")]
	[InlineData("GET", "/signup", "placecontext.io.example.test", "")]
	public async Task Legacy_requests_never_reach_local_signup_or_redirect(string method, string path,
		string host, string query)
	{
		var context = Request(method, path, host);
		context.Request.QueryString = new QueryString(query);
		await new HostedSignupMiddleware(UnexpectedNext, Destination()).InvokeAsync(context);
		Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
		Assert.False(context.Response.Headers.ContainsKey("Location"));
	}

	[Theory]
	[InlineData("POST", "/auth/signup", false)]
	[InlineData("POST", "/auth/signup/verify", false)]
	[InlineData("GET", "/auth/signup/complete", false)]
	[InlineData("POST", "/auth/workspace", true)]
	[InlineData("GET", "/login", true)]
	[InlineData("GET", "/setup", true)]
	public async Task Unset_or_unrelated_routes_keep_existing_behavior(string method, string path, bool enabled)
	{
		var context = Request(method, path);
		var passed = false;
		await new HostedSignupMiddleware(_ =>
		{
			passed = true;
			return Task.CompletedTask;
		}, enabled ? Destination() : Destination(null)).InvokeAsync(context);
		Assert.True(passed);
	}

	private static Task UnexpectedNext(HttpContext _) => throw new InvalidOperationException("Unexpected local handling");

	private static DefaultHttpContext Request(string method, string path, string host = "placecontext.io")
	{
		var context = new DefaultHttpContext();
		context.Request.Method = method;
		context.Request.Path = path;
		context.Request.Host = new HostString(host);
		return context;
	}
}
