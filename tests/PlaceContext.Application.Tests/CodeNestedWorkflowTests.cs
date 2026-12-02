using System.Text.Json;
using PlaceContext.Application.CodeSync;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;

public sealed class CodeNestedWorkflowTests
{
	private static readonly CodeWorkflowStep Job = new("job", Job: "work", Key: "work");
	private static readonly CodeWorkflowStep Human = new("humanInput", Instructions: "Approve?", ResponseField: "approved", Key: "approve");

	private static CodeWorkflowStep Child(string key, bool routed = false) => new(
		"subWorkflow", Key: "child", ChildWorkflow: key,
		NextStep: routed ? "approve" : null, When: routed ? "eq:ready:true" : null);

	private static CodeWorkflowDefinition Flow(string key, params CodeWorkflowStep[] steps) => new(key, key, null, steps);

	private static CodeManifest Manifest(params CodeWorkflowDefinition[] workflows) =>
		new(8, "orders", [new("work", "Work", null, [], JsonSerializer.Deserialize<JsonElement>("{}"))], workflows);

	[Fact]
	public void Maps_a_named_child_to_a_portal_action_and_orders_dependencies_before_parents()
	{
		var child = Child("fulfil", routed: true);
		var manifest = Manifest(Flow("orders", child, Human), Flow("fulfil", Job)) with
		{
			Agents = [new("reviewer", "Reviewer")],
			Queues = [new("orders", "orders", "Orders")]
		};
		CodeManifestMapping.Validate(manifest);
		Assert.Equal(new[] { "fulfil", "orders" }, CodeManifestMapping.OrderWorkflows(manifest).Select(workflow => workflow.Key));

		var id = Guid.NewGuid();
		var stage = CodeManifestMapping.ToStage(child, new Dictionary<string, Guid>(),
			workflows: new Dictionary<string, CodeManifestMapping.WorkflowTarget> { ["fulfil"] = new(id, "Fulfil order") });
		var action = Assert.IsType<SubWorkflowChainAction>(stage.Action);
		Assert.Equal(id, action.WorkflowId);
		Assert.Equal("Fulfil order", action.WorkflowName);
		Assert.Empty(stage.JobIds);
		Assert.IsType<ConditionGate>(stage.Gate);
		Assert.Equal("approve", stage.Routing!.NextStep);
		Assert.DoesNotContain("ChildWorkflow", JsonSerializer.Serialize(Job));
	}

	[Fact]
	public void Rejects_wrong_version_and_mixed_step_fields()
	{
		var child = Child("fulfil");
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", child), Flow("fulfil", Job)) with { Version = 7, Agents = [new("reviewer", "Reviewer")] }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", Job))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", child with { Key = null }), Flow("fulfil", Job))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", child with { Job = "work" }), Flow("fulfil", Job))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", Job with { ChildWorkflow = "fulfil" }), Flow("fulfil", Job))));
	}

	[Fact]
	public void Rejects_unknown_and_cyclic_dependencies_and_checks_depth_for_memoized_children()
	{
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", Child("missing")))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", Child("orders")))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(Flow("orders", Child("fulfil")), Flow("fulfil", Child("orders")))));

		var chain = Enumerable.Range(1, 8).Reverse().Select(depth => depth == 8
			? Flow("level8", Job)
			: Flow($"level{depth}", Child($"level{depth + 1}"))).ToArray();
		CodeManifestMapping.Validate(Manifest(chain));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest([.. chain, Flow("level0", Child("level1"))])));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest([Flow("level0", Child("level1")), .. chain.Reverse()])));
	}

	[Fact]
	public void Rejects_interactive_child_steps_even_in_a_transitive_child()
	{
		var parent = Flow("orders", Child("fulfil"));
		var child = Flow("fulfil", Child("check"));
		var external = new CodeWorkflowStep("agentInput", Instructions: "Review", ResponseField: "decision", AgentProvider: "external", Key: "review");
		foreach (var step in new[] { Human, external, Job with { DelaySeconds = 10 } })
		{
			var error = Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(parent, child, Flow("check", step))));
			Assert.Contains("run automatically", error.Message);
		}
	}
}
