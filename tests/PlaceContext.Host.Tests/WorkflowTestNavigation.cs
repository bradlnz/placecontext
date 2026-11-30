using Microsoft.AspNetCore.Components;

namespace PlaceContext.Host.Tests;

internal sealed class WorkflowTestNavigation : NavigationManager
{
    public WorkflowTestNavigation() => Initialize("http://localhost/", "http://localhost/");
    protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).AbsoluteUri;
}
