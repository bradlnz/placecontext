using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PlaceContext.Infrastructure.Workload;

namespace PlaceContext.Host.Tests;

public sealed class DotnetSecurityBaselineTests
{
	[Fact]
	public void Build_and_container_versions_include_the_November_2026_security_update()
	{
		var root = new DirectoryInfo(AppContext.BaseDirectory);
		while (root is not null && !File.Exists(Path.Combine(root.FullName, "PlaceContext.slnx")))
		{
			root = root.Parent;
		}
		Assert.NotNull(root);

		using var global = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "global.json")));
		var sdk = global.RootElement.GetProperty("sdk");
		var sdkVersion = Version.Parse(sdk.GetProperty("version").GetString()!);
		Assert.True(sdkVersion >= new Version(10, 0, 404));
		Assert.False(sdk.GetProperty("allowPrerelease").GetBoolean());

		var properties = XDocument.Load(Path.Combine(root.FullName, "Directory.Build.props"));
		var runtimeVersion = Version.Parse(properties.Descendants("RuntimeFrameworkVersion").Single().Value);
		Assert.True(runtimeVersion >= new Version(10, 0, 15));
		Assert.True(Environment.Version >= runtimeVersion);

		var docker = File.ReadAllText(Path.Combine(root.FullName, "Dockerfile"));
		var sdkImage = PinnedImage(docker, "sdk", sdkVersion);
		PinnedImage(docker, "aspnet", runtimeVersion);
		Assert.Equal(sdkImage, new WorkloadRunnerOptions().Runtimes["dotnet"].BaseImage);
	}

	private static string PinnedImage(string docker, string image, Version version)
	{
		var reference = Regex.Escape($"mcr.microsoft.com/dotnet/{image}:{version}");
		var match = Regex.Match(docker, $@"^FROM (?:--platform=\S+ )?({reference}@sha256:[0-9a-f]{{64}}) AS \w+\r?$",
			RegexOptions.Multiline);
		Assert.True(match.Success, $"Expected a digest-pinned {image} image for {version}.");
		return match.Groups[1].Value;
	}
}
