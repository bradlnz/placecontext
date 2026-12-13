using Microsoft.AspNetCore.Components;
using PlaceContext.Host.Components.Models;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Tenancy;

namespace PlaceContext.Host.Components.ViewModels;

public sealed class SettingsLayoutViewModel : PageViewModel
{
    public const string ApiTokensPath = "api-tokens";
    private static readonly IReadOnlyList<SettingsItem> Items =
    [
        new("Workspace", "Branding", "branding"),
        new("Workspace", "Navigation", "menu"),
        new("Workspace", "Timezone", "locality"),
        new("Workspace", "Cloud & usage", "cloud"),
        new("Execution", "Cluster", "cluster"),
        new("Project", "Events", "events"),
        new("Access", "OAuth & SSO", "authentication"),
        new("Providers", "Models", "models"),
        new("Providers", "MCP servers", "mcp"),
        new("Providers", "Communications", "communications"),
        new("Access", "Members & roles", "access"),
        new("Access", "API tokens", ApiTokensPath),
        new("Maintenance", "Artifact filters", "artifacts"),
        new("Maintenance", "Backup", "backup"),
    ];
    private readonly NavigationManager _navigation;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICurrentUser _currentUser;
    private readonly PortalUiState? _ui;
    private bool _canManageEvents;
    private readonly bool _managedHosting;
    private readonly bool _cloudTenant;

    public SettingsLayoutViewModel(
        NavigationManager navigation,
        IServiceScopeFactory scopeFactory,
        ICurrentUser currentUser,
        PortalUiState? ui = null,
        Microsoft.Extensions.Options.IOptions<PlaceContext.Application.Billing.RunBillingDeploymentOptions>? hosting = null,
        IConfiguration? configuration = null
    )
    {
        _navigation = navigation;
        _scopeFactory = scopeFactory;
        _currentUser = currentUser;
        _ui = ui;
        _managedHosting = hosting?.Value.ManagedHosting == true;
        _cloudTenant = CloudTenantExperience.IsEnabled(configuration);
    }

    public bool ExternalCloud => _cloudTenant;
    public string Description => _cloudTenant ? "Manage project access, integrations and workspace preferences." : "Configure workspace access, providers, execution and maintenance.";

    public bool NavigationOpen
    {
        get; private set;
    }
    public IEnumerable<SettingsItem> VisibleItems => Items
        .Where(item => !_cloudTenant || item.Path != "cluster")
        .Where(item => item.Path != "cloud" || _managedHosting || _cloudTenant).Where(item => item.Path == "events"
        ? _canManageEvents && _ui?.CurrentProjectId is not null
        : IsDefaultAdmin || item.Path == ApiTokensPath)
        .Select(item => !_cloudTenant ? item : item with { Label = item.Path switch {
            "cloud" => "Billing & account", "authentication" => "Company sign-in",
            "access" => "Project access", "backup" => "Import & export", _ => item.Label } });
    public string Search { get; set; } = "";
    public IEnumerable<IGrouping<string, SettingsItem>> VisibleGroups => VisibleItems
        .Where(item => string.IsNullOrWhiteSpace(Search) || (item.Group + " " + item.Label).Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))
        .GroupBy(item => item.Group);
    public string ActiveLabel =>
        VisibleItems.FirstOrDefault(item => IsActive(item.Path))?.Label ?? "Choose a section";
    public bool IsDefaultAdmin
    {
        get; private set;
    }

    public void ToggleNavigation() => NavigationOpen = !NavigationOpen;

    public void CloseNavigation() => NavigationOpen = false;

    public bool IsActive(string path)
    {
        var currentPath = new Uri(_navigation.Uri).AbsolutePath;
        return currentPath.Equals(Href(path), StringComparison.OrdinalIgnoreCase)
            || path == "cloud" && currentPath.Equals("/cloud", StringComparison.OrdinalIgnoreCase)
            || path == "cluster" && currentPath.Equals("/cluster", StringComparison.OrdinalIgnoreCase);
    }

    public string Href(string path) => path == "events"
        ? $"/project/{_ui?.CurrentProjectId}/events"
        : $"/settings/{path}";

    public async Task InitializeAsync()
    {
        IsDefaultAdmin = false;
        _canManageEvents = false;
        if (_currentUser.IsAuthenticated)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            IsDefaultAdmin = await scope
                .ServiceProvider.GetRequiredService<IPermissionService>()
                .HasAsync(Permission.SettingsManage);
            _canManageEvents = await scope.ServiceProvider.GetRequiredService<IPermissionService>()
                .HasAsync(Permission.EventsManage);
        }
        NotifyStateChanged();
    }

}
