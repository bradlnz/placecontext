using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using PlaceContext.Application.Billing;
using PlaceContext.Application.Cluster;
using PlaceContext.Application.Communications;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.DatabaseInspection;
using PlaceContext.Application.Features;
using PlaceContext.Application.Hosting;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Auth;
using PlaceContext.Infrastructure.Billing;
using PlaceContext.Infrastructure.Networking;
using PlaceContext.Infrastructure.Tenancy;

namespace PlaceContext.Host.Tests;

public sealed class CloudProductBoundaryTests
{
    private static readonly CloudTenantPolicy Cloud = new(true);
    private static IConfiguration Config(bool cloud = true, string? workspace = "1234567890abcdef1234567890abcdef") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [CloudTenantExperience.ConfigurationKey] = cloud.ToString(),
            ["PlaceContext:Cloud:DashboardUrl"] = "https://cloud.example/dashboard",
            ["PlaceContext:Cloud:WorkspaceId"] = workspace,
            ["PlaceContext:Sso:Authority"] = "https://provider.example/",
            ["PlaceContext:Sso:ClientId"] = "internal-client"
        }).Build();

    [Theory]
    [InlineData("/settings/database")]
    [InlineData("/PROJECT/12345678-90ab-cdef-1234-567890abcdef/NETWORKING/")]
    [InlineData("/auth/signup/verify")]
    [InlineData("/auth/accept-invite")]
    [InlineData("/auth/impersonate")]
    [InlineData("/api/billing/stripe/webhook")]
    public void Operator_and_local_account_routes_are_unavailable_only_in_cloud(string path)
    {
        Assert.True(CloudTenantExperience.IsUnavailablePath(path, Config()));
        Assert.False(CloudTenantExperience.IsUnavailablePath(path, Config(false)));
    }

    [Theory]
    [InlineData("/auth/sso")]
    [InlineData("/auth/setup/status")]
    [InlineData("/auth/impersonate/stop")]
    [InlineData("/settings/api-tokens")]
    [InlineData("/backup/export")]
    [InlineData("/project/12345678-90ab-cdef-1234-567890abcdef/data")]
    public void Customer_work_and_recovery_routes_remain_available(string path) =>
        Assert.False(CloudTenantExperience.IsUnavailablePath(path, Config()));

    [Fact]
    public void Sign_in_settings_link_is_workspace_scoped_and_falls_back_safely()
    {
        Assert.Equal("https://cloud.example/settings/sso?workspace=1234567890abcdef1234567890abcdef",
            CloudTenantExperience.SignInSettingsUrl(Config()));
        Assert.Equal("https://cloud.example/settings", CloudTenantExperience.SignInSettingsUrl(Config(workspace: "../other")));
    }

    [Fact]
    public async Task External_cloud_never_calls_legacy_billing_or_provisioning_services()
    {
        var vm = new CloudWorkspaceViewModel(null!, null!, Options.Create(new RunBillingDeploymentOptions { ManagedHosting = true }),
            null!, Config(), new Navigation(), null!);
        Assert.True(vm.ExternalCloud);
        Assert.False(vm.Enabled);
        await vm.LoadAsync();
        await vm.RetryAsync();
        await vm.CheckoutAsync("basic");
        await vm.ManageAsync();
        Assert.Null(vm.Workspace);
        Assert.Null(vm.Usage);
    }

    [Fact]
    public void Cloud_sso_does_not_expose_or_generate_server_configuration()
    {
        var vm = new AuthenticationSettingsViewModel(Config(), new Navigation());
        vm.Initialize();
        vm.Generate(true);
        Assert.True(vm.ExternalCloud);
        Assert.Empty(vm.Authority);
        Assert.Empty(vm.ClientId);
        Assert.Null(vm.Generated);
    }

    [Fact]
    public async Task Dispatcher_rejects_operator_commands_before_resolving_a_handler()
    {
        var dispatcher = new PlaceContext.Application.Cqrs.Dispatcher(null!, null!, Cloud);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => dispatcher.Query(new GetClusterInfoQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => dispatcher.Query(new ListDatabaseTablesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => dispatcher.Query(new QueryDatabaseQuery("SELECT * FROM users")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => dispatcher.Send(new CreateRoleCommand("Local admin", [])));
        Cloud.EnsureDispatchAllowed(new CreateProjectCommand("/tmp/project", "Customer project"));
        new CloudTenantPolicy(false).EnsureDispatchAllowed(new GetClusterInfoQuery());
    }

    [Fact]
    public async Task Cloud_database_inspection_is_denied_even_before_owner_lookup()
    {
        var access = new DatabaseInspectionAccess(null!, null!, null!, Cloud);
        Assert.False(await access.CanReadAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.EnsureAsync());
    }

    [Fact]
    public async Task Network_changes_are_denied_but_export_has_an_empty_network_catalog()
    {
        var networks = new DbWorkerNetworkService(null!, null!, null!, Cloud);
        var exported = await networks.LoadAsync(Guid.NewGuid());
        Assert.Empty(exported.Networks);
        Assert.Empty(exported.Assignments);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => networks.SaveAsync(null!));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => networks.DeleteAsync(Guid.NewGuid(), Guid.NewGuid(), 1));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => networks.AssignAsync(Guid.NewGuid(), Guid.NewGuid(), null, null));
    }

    [Fact]
    public async Task Local_membership_mutations_cannot_bypass_the_cloud_screen()
    {
        var members = new MembershipService(null!, null!, null!, Cloud);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => members.CreateInviteAsync("new@example.test", "Member"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => members.AcceptInviteAsync("stale-invite", "Name", "password"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => members.SetRoleAsync(Guid.NewGuid(), "Admin"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => members.DeleteMemberAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Billing_and_account_mfa_are_guarded_at_the_service_boundary()
    {
        var billing = new PaymentBillingPortal(null!, null!, null!, null!, null!, Cloud);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => billing.CheckoutAsync("basic", new Uri("https://tenant.example/")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => billing.PortalAsync(new Uri("https://tenant.example/")));
        var providers = new CommunicationProviderService(null!, null!, null!, null!, Cloud);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => providers.SetTwoFactorAsync(Guid.NewGuid(), true));
    }

    [Fact]
    public void Menu_customization_cannot_restore_operator_entries()
    {
        var cloud = new MenuConfigService(null!, null!, null!, null!, Cloud).DefaultLayout();
        Assert.DoesNotContain(cloud.Workspace, item => item.Id is "cluster" or "networking");
        var local = new MenuConfigService(null!, null!, null!, null!).DefaultLayout();
        Assert.Contains(local.Workspace, item => item.Id == "cluster");
        Assert.Contains(local.Workspace, item => item.Id == "networking");
    }

    [Fact]
    public void Cloud_help_does_not_send_customers_to_install_a_cluster()
    {
        var vm = new WikiViewModel(new PortalUiState(), Config());
        vm.SetParameters("setup");
        Assert.Equal("Getting started with Cloud", vm.Article!.Title);
        Assert.DoesNotContain(vm.Articles, article => article.Slug is "setup" or "cluster-and-nodes" or "sso-and-oauth");
        Assert.Contains("/onboarding", vm.Article.Html);
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://tenant.example/", "https://tenant.example/");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Unexpected navigation");
    }
}
