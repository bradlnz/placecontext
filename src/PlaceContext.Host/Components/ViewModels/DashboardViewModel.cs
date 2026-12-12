using Microsoft.AspNetCore.Components;
using PlaceContext.Application;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;

namespace PlaceContext.Host.Components.ViewModels;

public sealed class DashboardViewModel(
    PlaceContextService service,
    NavigationManager navigation,
    PortalUiState ui,
    IPermissionService permissions) : PageViewModel
{
    public bool Loading { get; private set; } = true;
    public string? Error { get; private set; }
    public bool HasProjects { get; private set; }

    public async Task LoadAsync()
    {
        Loading = true;
        Error = null;
        HasProjects = false;
        IReadOnlyList<ProjectSummaryView> projects;
        bool canOpenSetup;
        try
        {
            // A missing selection may just mean the layout is still loading.
            // Only a successful project query can establish an empty workspace.
            projects = await service.GetProjectsAsync();
            HasProjects = projects.Count > 0;
            canOpenSetup = !HasProjects && await permissions.HasAsync(Permission.SettingsManage);
        }
        catch
        {
            Error = "Could not load your projects. Please try again.";
            return;
        }
        finally
        {
            Loading = false;
        }

        if (!HasProjects)
        {
            ui.ClearProject();
        }
        if (canOpenSetup)
        {
            navigation.NavigateTo("/onboarding", replace: true);
        }
        else if (HasProjects && !projects.Any(project => project.Id == ui.CurrentProjectId))
        {
            ui.SetProject(projects[0].Id, projects[0].Name);
        }
    }
}
