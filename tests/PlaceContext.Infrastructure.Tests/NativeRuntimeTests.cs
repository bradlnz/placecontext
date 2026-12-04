using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PlaceContext.Application.Cluster;
using PlaceContext.Application.Tenancy;
using PlaceContext.Application.Workload;
using PlaceContext.Infrastructure.Workload;

namespace PlaceContext.Infrastructure.Tests;

public sealed class NativeRuntimeTests
{
	[Fact]
	public async Task Native_mode_keeps_database_and_sdk_dispatch_without_kubernetes_or_local_process_execution()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddInfrastructure(Configuration(
			("PlaceContext:Runtime:Mode", "native"),
			("PlaceContext:Qemu:Enabled", "true"),
			("PlaceContext:ContainerWorkflows:Enabled", "true")));
		await using var provider = services.BuildServiceProvider();
		Assert.Null(provider.GetService<k8s.IKubernetes>());
		Assert.False(provider.GetRequiredService<IOptions<VirtualMachineEnvironmentOptions>>().Value.Enabled);
		Assert.False(provider.GetRequiredService<IOptions<ContainerWorkflowOptions>>().Value.Enabled);
		Assert.Empty((await provider.GetRequiredService<IClusterInfoProvider>().GetClusterInfoAsync()).Nodes);
		Assert.Equal("native", await provider.GetRequiredService<ITenantRuntime>().EnsureAsync(Guid.NewGuid()));
		var runner = provider.GetRequiredService<IWorkloadRunner>();
		var request = new WorkloadRunRequest("test-image", "{}", new Dictionary<string, string>(),
			[], "test-run", null, null, null);
		var unavailable = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(request));
		Assert.Contains("cluster runtime", unavailable.Message);
	}

	[Theory]
	[InlineData("typo", "false")]
	[InlineData("native", "true")]
	public void Runtime_rejects_unknown_modes_and_native_managed_hosting(string mode, string managed)
	{
		Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddInfrastructure(Configuration(
			("PlaceContext:Runtime:Mode", mode),
			("PlaceContext:SaaS:ManagedHosting", managed))));
	}

	[Fact]
	public void Defaults_to_cluster_registrations()
	{
		var services = new ServiceCollection().AddInfrastructure(Configuration());
		Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(k8s.IKubernetes));
	}

	private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
		new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(
			pair => pair.Key, pair => (string?)pair.Value)).Build();
}
