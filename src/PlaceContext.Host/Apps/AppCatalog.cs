using Microsoft.Extensions.Options;
using PlaceContext.Application.Billing;

namespace PlaceContext.Host.Apps;

/// <summary>Read-only discovery, not an entitlement or a grant to use an app.</summary>
public sealed class AppCatalog
{
    public const int PageSize = 24;
    private readonly ManagedAppEntry[] _managedApps;

    public AppCatalog(IOptions<RunBillingDeploymentOptions> hosting, IConfiguration configuration)
    {
        ManagedHosting = hosting.Value.ManagedHosting;
        _managedApps = ManagedHosting
            ? (configuration.GetSection("PlaceContext:SaaS:AppCatalog").Get<ManagedAppEntry[]>() ?? [])
                .Where(IsValid)
                .GroupBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Distinct().Count() == 1)
                .Select(group => group.First())
                .OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];
    }

    public bool ManagedHosting { get; }
    public int ManagedCount => _managedApps.Length;

    public IReadOnlyList<ManagedAppEntry> Search(string? query, int page, out int total)
    {
        var term = query?.Trim() ?? "";
        var matches = term.Length == 0 ? _managedApps : _managedApps.Where(app =>
            app.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || app.Category.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        total = matches.Length;
        return matches.Skip(Math.Clamp(page, 0, Math.Max(0, total - 1) / PageSize) * PageSize)
            .Take(PageSize).ToArray();
    }

    private static bool IsValid(ManagedAppEntry app) =>
        app is not null && app.Id is { Length: > 0 and <= 80 }
        && app.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && IsLabel(app.Name) && IsLabel(app.Category);

    private static bool IsLabel(string? label) =>
        label is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(label)
        && !label.Any(char.IsControl);
}
