using Microsoft.Extensions.Options;
using Npgsql;
using PlaceContext.Infrastructure.ProjectData;
using PlaceContext.Infrastructure.Security;

namespace PlaceContext.Infrastructure.Tests;

public sealed class ProjectDatabaseTlsTests
{
	[Theory]
	[InlineData(false, null, SslMode.Prefer)]
	[InlineData(true, null, SslMode.VerifyFull)]
	[InlineData(true, "verify-full", SslMode.VerifyFull)]
	public async Task External_project_honors_the_transport_profile(bool strict, string? requested, SslMode expected)
	{
		var resolved = await Resolve(strict, requested);
		Assert.True(resolved.IsExternal);
		var options = new NpgsqlConnectionStringBuilder(resolved.ConnectionString);
		Assert.Equal(expected, options.SslMode);
		if (strict)
			Assert.Equal(GssEncryptionMode.Disable, options.GssEncryptionMode);
	}

	[Theory]
	[InlineData("disable")]
	[InlineData("require")]
	[InlineData("verify-ca")]
	public async Task Strict_mode_rejects_explicitly_weaker_project_settings(string requested)
	{
		await Assert.ThrowsAsync<InvalidOperationException>(() => Resolve(true, requested));
	}

	private static async Task<PlaceContext.Application.ProjectData.ProjectDatabaseConnection> Resolve(bool strict, string? mode)
	{
		var fixture = new ProjectDatabaseTlsFixture(mode);
		var resolver = new ProjectDatabaseConnectionResolver(Options.Create(new PlaceContextOptions()),
			fixture, fixture, new InternalDataTlsPolicy(strict));
		return await resolver.ResolveAsync(Guid.NewGuid());
	}
}
