using Microsoft.AspNetCore.Components;
using PlaceContext.Application;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed class DashboardLandingTests
{
    [Fact]
    public async Task Empty_workspace_owner_opens_onboarding_with_history_replacement()
    {
        var navigation = new Navigation();
        var vm = Create(new Queries(), navigation, new PortalUiState());
        await vm.LoadAsync();
        Assert.Equal("/onboarding", navigation.Destination);
        Assert.True(navigation.Replaced);
        Assert.False(vm.HasProjects);
        Assert.False(vm.Loading);
    }

    [Fact]
    public async Task Project_loading_is_not_treated_as_an_empty_workspace()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ProjectSummaryView>>();
        var navigation = new Navigation();
        var ui = new PortalUiState();
        var vm = Create(new Queries { Pending = pending.Task }, navigation, ui);
        var loading = vm.LoadAsync();
        Assert.True(vm.Loading);
        Assert.Null(navigation.Destination);
        var project = Project();
        pending.SetResult([project]);
        await loading;
        Assert.Null(navigation.Destination);
        Assert.Equal(project.Id, ui.CurrentProjectId);
        Assert.True(vm.HasProjects);
    }

    [Fact]
    public async Task Removing_the_last_project_clears_stale_navigation_before_onboarding()
    {
        var navigation = new Navigation();
        var ui = new PortalUiState();
        ui.SetProject(Guid.NewGuid(), "Removed project");
        await Create(new Queries(), navigation, ui).LoadAsync();
        Assert.Equal("/onboarding", navigation.Destination);
        Assert.Null(ui.CurrentProjectId);
        Assert.Null(ui.CurrentProjectName);
        Assert.Equal("/overview", new OnboardingViewModel(null!, navigation, ui, null!).DashboardUrl);
    }

    [Fact]
    public async Task Existing_project_selection_is_preserved()
    {
        var first = Project();
        var selected = Project();
        var ui = new PortalUiState();
        ui.SetProject(selected.Id, selected.Name);
        var navigation = new Navigation();
        await Create(new Queries { Projects = [first, selected] }, navigation, ui).LoadAsync();
        Assert.Equal(selected.Id, ui.CurrentProjectId);
        Assert.Null(navigation.Destination);
    }

    [Fact]
    public async Task Failed_query_shows_retry_and_does_not_redirect()
    {
        var queries = new Queries { Fail = true };
        var navigation = new Navigation();
        var vm = Create(queries, navigation, new PortalUiState());
        await vm.LoadAsync();
        Assert.NotNull(vm.Error);
        Assert.Null(navigation.Destination);
        queries.Fail = false;
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        Assert.Equal("/onboarding", navigation.Destination);
    }

    [Fact]
    public async Task Member_without_setup_permission_is_not_sent_to_a_forbidden_page()
    {
        var navigation = new Navigation();
        var vm = Create(new Queries(), navigation, new PortalUiState(), false);
        await vm.LoadAsync();
        Assert.Null(navigation.Destination);
        Assert.False(vm.HasProjects);
        Assert.Null(vm.Error);
    }

    [Fact]
    public void Skipping_setup_without_a_project_does_not_loop_to_the_root_redirect()
    {
        var navigation = new Navigation();
        var vm = new OnboardingViewModel(null!, navigation, new PortalUiState(), null!);
        Assert.False(vm.HasProject);
        vm.SkipGuide();
        Assert.Equal("/overview", navigation.Destination);
        Assert.Equal("/overview", vm.WorkflowsUrl);
        Assert.Equal("/overview", vm.DataUrl);
    }

    private static ProjectSummaryView Project() => new(Guid.NewGuid(), "Project", "/tmp/project", "active", false, 0, 0, 0);
    private static DashboardViewModel Create(Queries queries, Navigation navigation, PortalUiState ui, bool owner = true) =>
        new(new PlaceContextService(queries, null!, null!, null!), navigation, ui,
            new WorkflowEntryPointTestPermissions(owner ? [Permission.SettingsManage] : []));

    private sealed class Queries : IDispatcher
    {
        public IReadOnlyList<ProjectSummaryView> Projects { get; init; } = [];
        public Task<IReadOnlyList<ProjectSummaryView>>? Pending { get; init; }
        public bool Fail { get; set; }
        public async Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default)
        {
            Assert.IsType<GetProjectsQuery>(query);
            if (Fail) throw new InvalidOperationException("Database unavailable");
            return (TResult)(object)(Pending is null ? Projects : await Pending);
        }
        public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default) =>
            throw new InvalidOperationException("Landing page must not create projects");
    }

    private sealed class Navigation : NavigationManager
    {
        public string? Destination { get; private set; }
        public bool Replaced { get; private set; }
        public Navigation() => Initialize("https://workspace.example/", "https://workspace.example/");
        protected override void NavigateToCore(string uri, bool forceLoad) => Destination = uri;
        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Destination = uri;
            Replaced = options.ReplaceHistoryEntry;
        }
    }
}
