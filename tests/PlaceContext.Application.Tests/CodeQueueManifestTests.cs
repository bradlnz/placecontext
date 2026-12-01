using PlaceContext.Application.CodeSync;

namespace PlaceContext.Application.Tests;

public sealed class CodeQueueManifestTests
{
	private static CodeManifest Manifest(int version = 5) => new(version, "example", [],
		[new("feasibility", "Feasibility", null,
			[new("humanInput", Instructions: "Approve?", ResponseField: "approved", ResponseType: "yesNo")])],
		[new("intake", "feasibility", "Intake", MessageTtlSeconds: 1800, MaxAttempts: 1)]);

	[Fact]
	public void Version_five_allows_a_queue_linked_to_a_workflow_from_the_same_package()
	{
		CodeManifestMapping.Validate(Manifest());
		CodeManifestMapping.Validate(Manifest(2) with { Queues = null });
	}

	[Fact]
	public void Queue_declarations_fail_closed_for_old_versions_or_missing_workflows()
	{
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(2)));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest() with { Workflows = [] }));
	}

	[Fact]
	public void Invalid_policy_duplicate_keys_and_duplicate_names_are_rejected()
	{
		var manifest = Manifest();
		var queue = Assert.Single(manifest.Queues!);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Queues = [queue with { MessageTtlSeconds = 0 }] }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Queues = [queue, queue with { Name = "Another queue" }] }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Queues = [queue, queue with { Key = "different", Name = " intake " }] }));
	}
}
