using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PlaceContext.Infrastructure.Security;
using PlaceContext.Infrastructure.Workload;

namespace PlaceContext.Infrastructure.Tests;

public sealed class InternalHttpTransportTests
{
	[Theory]
	[InlineData(false, "http://placecontext.placecontext.svc.cluster.local")]
	[InlineData(true, "https://placecontext.placecontext.svc.cluster.local")]
	public void Managed_queue_clients_use_the_configured_origin(bool required, string expected)
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[InternalHttpTransport.RequiredKey] = required.ToString()
		}).Build();
		using var provider = new ServiceCollection().AddInfrastructure(config).BuildServiceProvider();
		var worker = provider.GetRequiredService<IOptions<WorkloadRunnerOptions>>().Value;
		Assert.Equal(expected, InternalHttpTransport.QueueApiOrigin(worker.RequireInternalHttps));
	}
}
