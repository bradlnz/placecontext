using System.Text.Json.Nodes;
using PlaceContext.Sdk;

static void Check(bool condition, string message)
{
	if (!condition) throw new InvalidOperationException(message);
}

static void Reject<T>(string message)
{
	try { new PlaceContextApp("invalid").Register<T>().Manifest(); }
	catch (ArgumentException ex) when (ex.Message.Contains(message, StringComparison.Ordinal)) { return; }
	throw new InvalidOperationException($"Expected validation mentioning '{message}'.");
}

static JsonNode StepOf(JsonObject manifest) => manifest["workflows"]![0]!["steps"]![0]!;
var plain = new PlaceContextApp("plain").Register<Plain>().Manifest();
Check(plain["version"]!.GetValue<int>() == 2 && !StepOf(plain).AsObject().ContainsKey("mcp"), "Unrestricted step changes the legacy wire.");
var restricted = new PlaceContextApp("scoped").Register<Scoped>().Manifest();
Check(restricted["version"]!.GetValue<int>() == 6, "Expected v6 for an MCP step.");
var step = StepOf(restricted);
var expected = JsonNode.Parse("""{"connectionId":"bbbbbbbb-bbbb-4bbb-bbbb-bbbbbbbbbbbb","tools":["lookup","Lookup.metadata"]}""");
Check(JsonNode.DeepEquals(step["mcp"], expected), "MCP binding does not match server wire.");
Check(step["connectionId"]!.GetValue<string>() == Fixtures.Model && step["agentId"]!.GetValue<string>() == Fixtures.Agent,
	"MCP binding changed the model or selected agent.");
var queued = new PlaceContextApp("queued").Register<QueuedScoped>().Manifest();
Check(queued["version"]!.GetValue<int>() == 6 && queued["queues"]!.AsArray().Count == 1,
	"A v6 workflow must preserve v5 queues.");
var composed = new PlaceContextApp("composed").Register<CodeAgent>().Register<CodeScoped>().Manifest();
Check(composed["version"]!.GetValue<int>() == 7 && composed["agents"]!.AsArray().Count == 1
	&& composed["queues"]!.AsArray().Count == 1, "Expected profiles and queues on v7.");
Check(StepOf(composed)["agentKey"]!.GetValue<string>() == "code-agent" && JsonNode.DeepEquals(StepOf(composed)["mcp"], expected),
	"Named agent and MCP restriction did not compose.");
Check(StepOf(composed)["delaySeconds"]!.GetValue<int>() == 4, "Expected a durable delay to survive MCP composition.");
var queuedPlain = new PlaceContextApp("legacy-queue").Register<PlainQueue>().Manifest();
Check(queuedPlain["version"]!.GetValue<int>() == 5, "Without MCP the queue manifest must remain v5.");

Reject<NoTools>("literal MCP tool names");
Reject<Duplicate>("literal MCP tool names");
Reject<Wildcard>("literal MCP tool names");
Reject<ZeroConnection>("existing MCP connection");
Reject<MissingSelector>("AgentId or AgentKey");
Reject<LegacyStep>("named agent task step");
Reject<Unplaced>("named agent task step");
try
{
	new PlaceContextApp("unassigned").Register<Unassigned>().Register<CodeScoped>().Manifest();
	throw new InvalidOperationException("Expected code-defined agent's unassigned connection to be rejected.");
}
catch (ArgumentException ex) when (ex.Message.Contains("must already be assigned", StringComparison.Ordinal)) { }

Console.WriteLine("The .NET scoped MCP contract passed.");

static class Fixtures
{
	public const string Model = "aaaaaaaa-aaaa-4aaa-aaaa-aaaaaaaaaaaa";
	public const string Mcp = "bbbbbbbb-bbbb-4bbb-bbbb-bbbbbbbbbbbb";
	public const string Agent = "cccccccc-cccc-4ccc-cccc-cccccccccccc";
}

[Workflow("plain")]
sealed class Plain
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test")]
	public static void Run() { }
}

[Workflow("scoped")]
sealed class Scoped
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup", "Lookup.metadata"])]
	public static void Run() { }
}

[Workflow("queue"), Queue("intake")]
sealed class QueuedScoped
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup"])]
	public static void Run() { }
}

[Workflow("legacy-queue"), Queue("intake")]
sealed class PlainQueue
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test")]
	public static void Run() { }
}

[Agent("code-agent", McpConnectionIds = [Fixtures.Mcp])]
sealed class CodeAgent { }

[Agent("code-agent")]
sealed class Unassigned { }

[Workflow("code-scoped"), Queue("intake")]
sealed class CodeScoped
{
	[Step("task", DelaySeconds = 4), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentKey = "code-agent", McpConnectionId = Fixtures.Mcp, McpTools = ["lookup", "Lookup.metadata"])]
	public static void Run() { }
}

[Workflow("no-tools")]
sealed class NoTools
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = [])]
	public static void Run() { }
}

[Workflow("duplicate")]
sealed class Duplicate
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup", "lookup"])]
	public static void Run() { }
}

[Workflow("wildcard")]
sealed class Wildcard
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup*"])]
	public static void Run() { }
}

[Workflow("zero")]
sealed class ZeroConnection
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = "00000000-0000-0000-0000-000000000000", McpTools = ["lookup"])]
	public static void Run() { }
}

[Workflow("missing")]
sealed class MissingSelector
{
	[Step("task"), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		McpConnectionId = Fixtures.Mcp, McpTools = ["lookup"])]
	public static void Run() { }
}

[Workflow("legacy")]
sealed class LegacyStep
{
	[Step(1), AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup"])]
	public static void Run() { }
}

sealed class Unplaced
{
	[AgentTask("run", "Review", "summary", Fixtures.Model, "test",
		AgentId = Fixtures.Agent, McpConnectionId = Fixtures.Mcp, McpTools = ["lookup"])]
	public static void Run() { }
}
