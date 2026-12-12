namespace PlaceContext.Host;

/// <summary>Presentation mode for tenants provisioned by the external Cloud control plane.
/// Separate from the legacy in-app SaaS billing/runtime deployment setting.</summary>
public static class CloudTenantExperience
{
    public const string ConfigurationKey = "PlaceContext:Cloud:ManagedTenant";
    public static bool IsEnabled(IConfiguration? configuration) =>
        configuration?.GetValue<bool>(ConfigurationKey) == true;

    public static bool IsUnavailablePath(string path, IConfiguration? configuration)
    {
        if (!IsEnabled(configuration)) return false;
        path = path.TrimEnd('/');
        if (new[] { "/cluster", "/settings/cluster", "/settings/database", "/signup", "/setup",
            "/auth/setup", "/auth/setup/cli", "/join", "/auth/accept-invite", "/auth/impersonate",
            "/api/billing/stripe/webhook" }.Contains(path, StringComparer.OrdinalIgnoreCase)) return true;
        if (path.Equals("/auth/signup", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/auth/signup/", StringComparison.OrdinalIgnoreCase)) return true;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3 && parts[0].Equals("project", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(parts[1], out _) && parts[2].Equals("networking", StringComparison.OrdinalIgnoreCase);
    }

    public static string? AccountUrl(IConfiguration? configuration) =>
        DashboardUrl(configuration) is { } dashboard ? new Uri(new Uri(dashboard), "/settings").AbsoluteUri : null;

    public static string? SignInSettingsUrl(IConfiguration? configuration)
    {
        var account = AccountUrl(configuration);
        var workspace = configuration?["PlaceContext:Cloud:WorkspaceId"];
        return account is not null && Guid.TryParseExact(workspace, "N", out _)
            ? new Uri(new Uri(account), "/settings/sso?workspace=" + workspace).AbsoluteUri : account;
    }

    public static string? DashboardUrl(IConfiguration? configuration)
    {
        var value = configuration?["PlaceContext:Cloud:DashboardUrl"];
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.AbsoluteUri : null;
    }
}
