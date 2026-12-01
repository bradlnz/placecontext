using System.Text.Json;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Dtos;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;
public sealed class CodeManifestTests
{
    private static CodeManifest Manifest() => new(1, "orders", [new("prepare", "Prepare", null, [new JobParameterDto("customer")], JsonSerializer.Deserialize<JsonElement>("{}"))], [new("order", "Order", null, [new("job", Job: "prepare")])]);
    [Fact]
    public void Maps_defaults_and_function_selector_without_running_code()
    {
        var manifest = Manifest();
        CodeManifestMapping.Validate(manifest);
        var request = CodeManifestMapping.ToJobRequest(manifest, manifest.Jobs[0]);
        Assert.Equal("prepare", request.SdkFunction);
        Assert.Equal("{}", Assert.Single(request.InputPayloads!));
        Assert.Equal("customer", Assert.Single(request.Parameters!).Name);
    }

    [Fact]
    public void Rejects_duplicate_keys_unknown_jobs_and_unsupported_step_types()
    {
        var manifest = Manifest();
        Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Jobs = [manifest.Jobs[0], manifest.Jobs[0]] }));
		Assert.Throws<ArgumentException>(() => CodeManifestMapping.Validate(manifest with { Version = int.MaxValue }));
        Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(new("job", Job: "missing"), new Dictionary<string, Guid>()));
        Assert.Throws<ArgumentException>(() => CodeManifestMapping.ToStage(new("arbitrary"), new Dictionary<string, Guid>()));
    }

    [Theory]
    [InlineData("humanInput", "external")]
    [InlineData("agentInput", "automatic")]
    [InlineData("agentTask", "automatic")]
    public void Typed_steps_reuse_existing_loop_actions(string type, string provider)
    {
        var stage = CodeManifestMapping.ToStage(new(type, Instructions: "Review", ResponseField: "review", ConnectionId: type == "agentTask" ? Guid.NewGuid() : null, Model: type == "agentTask" ? "test-model" : null, When: "eq:approved:true"), new Dictionary<string, Guid>());
        var action = Assert.IsType<LoopChainAction>(stage.Action);
        Assert.Equal(type, action.Type);
        Assert.Equal(provider, action.AgentProvider);
        Assert.IsType<ConditionGate>(stage.Gate);
    }
}
