using Microsoft.AspNetCore.Components;

namespace PlaceContext.Host.Components.ViewModels;

public sealed class RoutesViewModel(NavigationManager navigation, IConfiguration? configuration = null)
    : PageViewModel,
        IComponentViewModel,
        IDisposable
{
    public void NavigateToLocked() => navigation.NavigateTo(
        CloudTenantExperience.IsUnavailablePath(new Uri(navigation.Uri).AbsolutePath, configuration)
            ? navigation.Uri : "/locked", forceLoad: true);

    public void Dispose() => Detach();
}
