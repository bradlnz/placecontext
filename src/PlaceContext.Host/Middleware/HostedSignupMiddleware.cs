namespace PlaceContext.Host.Tenancy;

/// <summary>Hands off only fresh navigation, never credentials or verification tickets.</summary>
public sealed class HostedSignupMiddleware(RequestDelegate next, HostedSignupDestination destination)
{
	public Task InvokeAsync(HttpContext context)
	{
		var request = context.Request;
		if (destination.Url is null
			|| !request.Path.StartsWithSegments("/signup") && !request.Path.StartsWithSegments("/auth/signup"))
		{
			return next(context);
		}

		context.Response.Headers.CacheControl = "no-store";
		context.Response.Headers["Referrer-Policy"] = "no-referrer";
		if (HttpMethods.IsGet(request.Method)
			&& (request.Path.Equals("/signup") || request.Path.Equals("/signup/"))
			&& !request.Query.ContainsKey("verify")
			&& string.Equals(request.Host.Host, destination.EntryHost, StringComparison.OrdinalIgnoreCase))
		{
			context.Response.Redirect(destination.Url.AbsoluteUri);
		}
		else
		{
			// Disable all legacy signup writes, including stale forms and ticket exchanges.
			context.Response.StatusCode = StatusCodes.Status404NotFound;
		}
		return Task.CompletedTask;
	}
}
