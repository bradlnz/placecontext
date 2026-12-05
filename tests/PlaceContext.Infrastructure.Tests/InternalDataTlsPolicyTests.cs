using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PlaceContext.Infrastructure.Security;
using PlaceContext.Infrastructure.Workload;

namespace PlaceContext.Infrastructure.Tests;

public sealed class InternalDataTlsPolicyTests
{
	private const string Postgres = "Host=db.test;Username=owner;Password=fixture-private";
	private const string Verified = ";SSL Mode=VerifyFull;GSS Encryption Mode=Disable";

	[Theory]
	[InlineData("")]
	[InlineData(";SSL Mode=Prefer;GSS Encryption Mode=Disable")]
	[InlineData(";SSL Mode=Require;GSS Encryption Mode=Disable")]
	[InlineData(";SSL Mode=VerifyCA;GSS Encryption Mode=Disable")]
	[InlineData(";SSL Mode=VerifyFull")]
	[InlineData(";SSL Mode=VerifyFull;GSS Encryption Mode=Disable;Trust Server Certificate=true")]
	public void Rejects_postgres_without_verified_tls(string suffix)
	{
		var error = Assert.Throws<InvalidOperationException>(() =>
			new InternalDataTlsPolicy(true).ValidatePostgres(Postgres + suffix, "platform database"));
		Assert.DoesNotContain("fixture-private", error.ToString());
	}

	[Fact]
	public void Rejects_non_tcp_postgres_endpoints_and_redacts_malformed_config()
	{
		var policy = new InternalDataTlsPolicy(true);
		Assert.Throws<InvalidOperationException>(() => policy.ValidatePostgres(
			"Host=db.test,/run/postgresql;Username=owner" + Verified, "platform database"));
		var error = Assert.Throws<InvalidOperationException>(() => policy.ValidatePostgres(
			Postgres + ";SSL Mode=fixture-private", "platform database"));
		Assert.DoesNotContain("fixture-private", error.ToString());
	}

	[Fact]
	public void Strict_configuration_accepts_verified_endpoints_and_disables_the_worker_cache()
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[InternalDataTlsPolicy.ConfigurationKey] = "true",
			["PlaceContext:ConnectionString"] = Postgres + Verified,
			["PlaceContext:Redis:ConnectionString"] = "redis.test:6380,ssl=true",
			["PlaceContext:ObjectStore:Endpoint"] = "https://artifacts.test",
			["PlaceContext:WorkloadRunner:WarmDependencyCache"] = "true"
		}).Build();
		using var provider = new ServiceCollection().AddInfrastructure(config).BuildServiceProvider();
		Assert.True(provider.GetRequiredService<InternalDataTlsPolicy>().Required);
		Assert.False(provider.GetRequiredService<IOptions<WorkloadRunnerOptions>>().Value.WarmDependencyCache);
	}

	[Fact]
	public void Startup_rejects_plaintext_configurations_in_strict_mode_but_not_by_default()
	{
		var settings = new Dictionary<string, string?>
		{
			["PlaceContext:ConnectionString"] = Postgres,
			["PlaceContext:Redis:ConnectionString"] = "redis.test:6379",
			["PlaceContext:ObjectStore:Endpoint"] = "http://artifacts.test",
		};
		IConfiguration Read() => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
		new ServiceCollection().AddInfrastructure(Read());

		settings[InternalDataTlsPolicy.ConfigurationKey] = "true";
		Assert.Contains("PlaceContext:ConnectionString", Assert.Throws<InvalidOperationException>(
			() => new ServiceCollection().AddInfrastructure(Read())).Message);

		settings["PlaceContext:ConnectionString"] = Postgres + Verified;
		Assert.Contains("Redis:ConnectionString", Assert.Throws<InvalidOperationException>(
			() => new ServiceCollection().AddInfrastructure(Read())).Message);

		settings["PlaceContext:Redis:ConnectionString"] = "redis.test:6380,ssl=true";
		Assert.Contains("ObjectStore:Endpoint", Assert.Throws<InvalidOperationException>(
			() => new ServiceCollection().AddInfrastructure(Read())).Message);
	}

	[Theory]
	[InlineData(InternalTransportRequirements.DeploymentProfileKey, "production")]
	[InlineData("PlaceContext:SaaS:ManagedHosting", "true")]
	public void Production_cannot_disable_http_or_data_tls(string profileKey, string profileValue)
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[profileKey] = profileValue,
			[InternalDataTlsPolicy.ConfigurationKey] = "false",
			[InternalHttpTransport.RequiredKey] = "false",
			["PlaceContext:ConnectionString"] = Postgres,
		}).Build();

		Assert.True(InternalTransportRequirements.RequireHttpTls(config));
		Assert.Contains("VerifyFull", Assert.Throws<InvalidOperationException>(
			() => new ServiceCollection().AddInfrastructure(config)).Message);
	}

	[Fact]
	public async Task Https_only_client_rejects_a_plaintext_request_before_network_dispatch()
	{
		var client = HttpsOnlyS3ClientFactory.Instance.CreateHttpClient(new Amazon.S3.AmazonS3Config());
		var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://objects.test"));
		Assert.Contains("non-HTTPS", error.Message);
	}
}
