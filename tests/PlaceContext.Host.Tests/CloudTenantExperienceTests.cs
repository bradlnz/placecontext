using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlaceContext.Application;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Tenancy;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed class CloudTenantExperienceTests
{
    private static IConfiguration Config(bool cloud = true) => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> {
            [CloudTenantExperience.ConfigurationKey] = cloud.ToString(),
            ["PlaceContext:Cloud:DashboardUrl"] = "https://cloud.example/dashboard",
            ["PlaceContext:WorkspaceRoot"] = "/tmp/cloud-tenant-test"
        }).Build();

    [Theory]
    [InlineData("/cluster")]
    [InlineData("/settings/cluster")]
    [InlineData("/SETTINGS/CLUSTER/")]
    public void Cluster_routes_only_exist_for_self_hosted_deployments(string path)
    {
        Assert.True(CloudTenantExperience.IsUnavailablePath(path, Config()));
        Assert.False(CloudTenantExperience.IsUnavailablePath(path, Config(false)));
        Assert.False(CloudTenantExperience.IsUnavailablePath("/settings/models", Config()));
    }

    [Fact]
    public async Task Cloud_onboarding_does_not_query_infrastructure_or_redirect_to_legacy_billing()
    {
        var navigation = new Navigation();
        var vm = new OnboardingViewModel(null!, navigation, new PortalUiState(), null!,
            Microsoft.Extensions.Options.Options.Create(new PlaceContext.Application.Billing.RunBillingDeploymentOptions { ManagedHosting = true }), Config());
        await vm.LoadAsync();
        Assert.True(vm.IsCloudTenant);
        Assert.Null(vm.Cluster);
        Assert.Null(navigation.Destination);
        Assert.Equal("https://cloud.example/dashboard", vm.CloudDashboardUrl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_cluster_link_matches_deployment_mode(bool cloud)
    {
        var identity = new Owner();
        using var services = new ServiceCollection().AddSingleton<IPermissionService>(identity).BuildServiceProvider();
        var vm = new SettingsLayoutViewModel(new Navigation(), services.GetRequiredService<IServiceScopeFactory>(),
            identity, configuration: Config(cloud));
        await vm.InitializeAsync();
        Assert.Equal(!cloud, vm.VisibleItems.Any(item => item.Path == "cluster"));
        Assert.Contains(vm.VisibleItems, item => item.Path == "models");
    }

    [Fact]
    public async Task Creating_a_cloud_project_uses_host_storage_and_opens_the_project()
    {
        var dispatcher = new Projects();
        var navigation = new Navigation();
        var ui = new PortalUiState();
        var vm = Create(dispatcher, navigation, ui);
        vm.ProjectName = "  My first project  ";
        await vm.CreateCloudProjectAsync();
        Assert.Null(vm.ProjectError);
        Assert.Equal("My first project", Assert.Single(dispatcher.Commands).Name);
        Assert.StartsWith("/tmp/cloud-tenant-test/projects/", dispatcher.Commands[0].Path);
        Assert.DoesNotContain("My first project", dispatcher.Commands[0].Path);
        Assert.Equal(dispatcher.ProjectId, ui.CurrentProjectId);
        Assert.Equal($"/project/{dispatcher.ProjectId}/dashboard", navigation.Destination);
    }

    [Fact]
    public async Task Retrying_after_a_lost_response_reuses_the_project_path()
    {
        var dispatcher = new Projects { Fail = true };
        var vm = Create(dispatcher, new Navigation(), new PortalUiState());
        vm.ProjectName = "Project";
        await vm.CreateCloudProjectAsync();
        Assert.NotNull(vm.ProjectError);
        Assert.False(vm.CreatingProject);
        dispatcher.Fail = false;
        await vm.CreateCloudProjectAsync();
        Assert.Null(vm.ProjectError);
        Assert.Equal(2, dispatcher.Commands.Count);
        Assert.Equal(dispatcher.Commands[0].Path, dispatcher.Commands[1].Path);
    }

    [Fact]
    public async Task Project_creation_requires_cloud_mode_permission_and_a_name()
    {
        var dispatcher = new Projects();
        var vm = Create(dispatcher, new Navigation(), new PortalUiState());
        await vm.CreateCloudProjectAsync();
        Assert.NotNull(vm.ProjectError);
        var denied = new OnboardingViewModel(new PlaceContextService(dispatcher, null!, null!, null!),
            new Navigation(), new PortalUiState(), null!, configuration: Config(),
            permissions: new WorkflowEntryPointTestPermissions());
        denied.ProjectName = "Project";
        await denied.CreateCloudProjectAsync();
        Assert.NotNull(denied.ProjectError);
        Assert.Empty(dispatcher.Commands);
        Assert.False(denied.CreatingProject);
    }

    private static OnboardingViewModel Create(Projects dispatcher, Navigation navigation, PortalUiState ui) =>
        new(new PlaceContextService(dispatcher, null!, null!, null!), navigation, ui, null!,
            configuration: Config(), permissions: new Owner());

    private sealed class Projects : IDispatcher
    {
        public Guid ProjectId { get; } = Guid.NewGuid();
        public bool Fail { get; set; }
        public List<CreateProjectCommand> Commands { get; } = [];
        public Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            throw new InvalidOperationException("Cloud onboarding must not query the cluster");
        public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default)
        {
            var create = Assert.IsType<CreateProjectCommand>(command);
            Commands.Add(create);
            if (Fail) throw new InvalidOperationException("Lost response");
            return Task.FromResult((TResult)(object)new ProjectSummaryView(ProjectId, create.Name!, create.Path, "active", false, 0, 0, 0));
        }
    }
    private sealed class Owner : ICurrentUser, IPermissionService
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public string Role => "Owner";
        public bool IsAuthenticated => true;
        public Task<bool> HasAsync(string permission, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlySet<string>>(Permission.All.ToHashSet());
        public Task<IReadOnlySet<string>> GetEffectivePermissionsForUserAsync(Guid userId, string roleName, CancellationToken ct = default) => GetEffectivePermissionsAsync(ct);
    }
    private sealed class Navigation : NavigationManager
    {
        public string? Destination { get; private set; }
        public Navigation() => Initialize("https://tenant.example/", "https://tenant.example/onboarding");
        protected override void NavigateToCore(string uri, bool forceLoad) => Destination = uri;
        protected override void NavigateToCore(string uri, NavigationOptions options) => Destination = uri;
    }
}
