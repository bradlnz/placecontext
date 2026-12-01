using System.Text.Json;
using PlaceContext.Application.CodeSync;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;

public sealed class CodeManifestRoutingTests
{
    private static CodeManifest Manifest(int version, params CodeWorkflowStep[] steps)
        => new(version, "sample", [new("work", "Work", null, [], JsonSerializer.Deserialize<JsonElement>("{}"))],
            [new("flow", "Flow", null, steps)]);

    private static CodeWorkflowStep Job(string? key = null, string? next = null, string? otherwise = null, string? when = null)
        => new("job", Job: "work", When: when, Key: key, NextStep: next, ElseStep: otherwise);

    [Fact]
    public void Legacy_manifests_are_still_valid_and_keep_their_original_fingerprint_shape()
    {
        var job = Job(when: "eq:approved:true");
        CodeManifestMapping.Validate(Manifest(1, job, Job()));
        var json = JsonSerializer.Serialize(job);
        Assert.DoesNotContain("\"Key\"", json);
        Assert.DoesNotContain("NextStep", json);
        Assert.DoesNotContain("ElseStep", json);
		Assert.DoesNotContain("DelaySeconds", json);
    }

    [Fact]
    public void Version_two_accepts_named_forward_routes_and_compound_conditions()
    {
        var first = Job("start", "approved", "rejected", "all:[\"eq:approved:true\",\"gte:score:80\"]");
        CodeManifestMapping.Validate(Manifest(2, first, Job("approved", "$end"), Job("rejected")));
        var stage = CodeManifestMapping.ToStage(first, new Dictionary<string, Guid> { ["work"] = Guid.NewGuid() });
        Assert.Equal("start", stage.Routing!.Key);
        Assert.Equal("approved", stage.Routing.NextStep);
        Assert.Equal("rejected", stage.Routing.ElseStep);
    }

	[Fact]
	public void Version_four_accepts_a_forward_timeout_only_route()
	{
		var handoff = new CodeWorkflowStep("humanInput", Instructions: "Approve?", ResponseField: "answer",
			Key: "review", NextStep: "approved", ResponseTimeoutSeconds: 90, OnTimeoutStep: "expired");
		CodeManifestMapping.Validate(Manifest(4, handoff, Job("approved"), Job("expired")));
		var stage = CodeManifestMapping.ToStage(handoff, new Dictionary<string, Guid>());
		var action = Assert.IsType<LoopChainAction>(stage.Action);
		Assert.Equal(90, action.ResponseTimeoutSeconds);
		Assert.Equal("expired", action.OnTimeoutStep);
		Assert.Null(stage.Gate);
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(3, handoff, Job("approved"), Job("expired"))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(4, handoff with { OnTimeoutStep = "review" }, Job("approved"))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(4, handoff with { OnTimeoutStep = "missing" }, Job("approved"))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(4, handoff with { ResponseTimeoutSeconds = null }, Job("approved"), Job("expired"))));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(4, handoff with { Type = "agentInput", AgentProvider = "jev" }, Job("approved"), Job("expired"))));
		CodeManifestMapping.Validate(Manifest(4, handoff with { Type = "agentInput", AgentProvider = "external" }, Job("approved"), Job("expired")));
	}

	[Fact]
	public void Version_three_maps_delay_to_a_durable_wait_gate()
	{
		var delayed = Job("delay") with { DelaySeconds = 300 };
		CodeManifestMapping.Validate(Manifest(3, Job("start", "delay", when: "eq:approved:true"), delayed));
		var stage = CodeManifestMapping.ToStage(delayed, new Dictionary<string, Guid> { ["work"] = Guid.NewGuid() });
		Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsType<WaitGate>(stage.Gate).Duration);
		Assert.Equal("delay", stage.Routing!.Key);
	}

	[Theory]
	[InlineData(1, "delay", null, 300, "version 3")]
	[InlineData(2, "delay", null, 300, "version 3")]
	[InlineData(3, null, null, 300, "named step")]
	[InlineData(3, "delay", "eq:approved:true", 300, "without a when")]
	[InlineData(3, "delay", null, 0, "positive")]
	[InlineData(3, "delay", null, -1, "positive")]
	public void Rejects_malformed_or_incompatible_delays(int version, string? key, string? when, int delay, string message)
	{
		var error = Assert.Throws<ArgumentException>(() =>
			CodeManifestMapping.Validate(Manifest(version, Job(key, when: when) with { DelaySeconds = delay })));
		Assert.Contains(message, error.Message);
	}

    [Theory]
    [InlineData(1, "start", "done", null, null, "version 2")]
    [InlineData(2, "done", null, null, null, "Duplicate")]
    [InlineData(2, "start", "start", null, null, "later step")]
    [InlineData(2, "start", "DONE", null, null, "Unknown")]
    [InlineData(2, "start", "missing", null, null, "Unknown")]
    [InlineData(2, "start", "", null, null, "Unknown")]
    [InlineData(2, "$end", null, null, null, "Invalid")]
    [InlineData(2, "start", null, "done", null, "requires a when")]
    [InlineData(2, "start", null, "done", "gte:score:not-a-number", "valid when")]
    public void Invalid_route_metadata_is_rejected_before_any_definition_is_saved(
        int version, string key, string? next, string? otherwise, string? when, string expected)
    {
        var error = Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(Manifest(version,
            Job(key, next, otherwise, when), Job("done"))));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void Version_two_allows_an_entirely_legacy_workflow_but_not_mixed_steps()
    {
        CodeManifestMapping.Validate(Manifest(2, Job(), Job()));
        var error = Assert.Throws<ArgumentException>(() =>
            CodeManifestMapping.Validate(Manifest(2, Job("start"), Job())));
        Assert.Contains("needs a key", error.Message);
        error = Assert.Throws<ArgumentException>(() =>
            CodeManifestMapping.Validate(Manifest(2, Job(next: "next"), Job("next"))));
        Assert.Contains("needs a key", error.Message);
    }

    [Fact]
    public void Named_omissions_terminate_and_unreachable_steps_are_rejected()
    {
        var guard = Job("start", "next", when: "eq:approved:true");
        var last = Job("next");
        CodeManifestMapping.Validate(Manifest(2, guard, last));
        var ids = new Dictionary<string, Guid> { ["work"] = Guid.NewGuid() };
        Assert.Equal("$end", CodeManifestMapping.ToStage(guard, ids).Routing!.ElseStep);
        Assert.Equal("$end", CodeManifestMapping.ToStage(last, ids).Routing!.NextStep);
        var error = Assert.Throws<ArgumentException>(() =>
            CodeManifestMapping.Validate(Manifest(2, Job("start"), last)));
        Assert.Contains("unreachable", error.Message);
    }

    [Fact]
    public void A_back_edge_is_rejected()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            CodeManifestMapping.Validate(Manifest(2, Job("start", "later"), Job("later", "start"))));
        Assert.Contains("later step", error.Message);
    }
}
