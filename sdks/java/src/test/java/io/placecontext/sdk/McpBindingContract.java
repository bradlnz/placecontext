package io.placecontext.sdk;

public final class McpBindingContract {
	private static final String MODEL = "10000000-0000-0000-0000-000000000001";
	private static final String AGENT = "10000000-0000-0000-0000-000000000002";
	private static final String MCP = "10000000-0000-0000-0000-000000000003";

	@Workflow("report") static class Legacy {
		@Step(key = "go")
		@AgentTask(value = "go", instructions = "Review", responseField = "result", connectionId = MODEL, model = "test", agentId = AGENT)
		public static void go() { }
	}
	@Workflow("report") static class Bound {
		@Step(key = "go")
		@AgentTask(value = "go", instructions = "Review", responseField = "result", connectionId = MODEL, model = "test", agentId = AGENT,
			mcp = @McpBinding(connectionId = MCP, tools = {"lookup.site", "read_asset"}))
		public static void go() { }
	}
	@Workflow("report") static class InvalidTools {
		@Step(key = "go")
		@AgentTask(value = "go", instructions = "Review", responseField = "result", connectionId = MODEL, model = "test", agentId = AGENT,
			mcp = @McpBinding(connectionId = MCP, tools = {"lookup.*"}))
		public static void go() { }
	}
	@Workflow("report") static class Unnamed {
		@Step(1)
		@AgentTask(value = "go", instructions = "Review", responseField = "result", connectionId = MODEL, model = "test", agentId = AGENT,
			mcp = @McpBinding(connectionId = MCP, tools = {"lookup.site"}))
		public static void go() { }
	}
	@Workflow("report") static class ByKey {
		@Step(key = "go")
		@AgentTask(value = "go", instructions = "Review", responseField = "result", connectionId = MODEL, model = "test", agentKey = "reviewer",
			mcp = @McpBinding(connectionId = MCP, tools = {"lookup.site"}))
		public static void go() { }
	}
	@Agent("reviewer") static class Ungranted { }
	@Agent(value = "reviewer", mcpConnectionIds = {MCP}) static class Granted { }

	public static void main(String[] args) throws Exception {
		var legacy = new PlaceContextApp("report").register(Legacy.class).manifest();
		var bound = new PlaceContextApp("report").register(Bound.class).manifest();
		var step = bound.getAsJsonArray("workflows").get(0).getAsJsonObject().getAsJsonArray("steps").get(0).getAsJsonObject();
		var binding = step.remove("mcp").getAsJsonObject();
		if (legacy.get("version").getAsInt() != 2 || bound.get("version").getAsInt() != 6
			|| binding.size() != 2 || !binding.get("connectionId").getAsString().equals(MCP)
			|| !binding.getAsJsonArray("tools").toString().equals("[\"lookup.site\",\"read_asset\"]")) throw new AssertionError("Unexpected MCP wire contract");
		bound.addProperty("version", 2);
		if (!legacy.equals(bound)) throw new AssertionError("Legacy declarations must not change");
		if (new PlaceContextApp("report").register(ByKey.class).register(Granted.class).manifest().get("version").getAsInt() != 7)
			throw new AssertionError("Agent profiles preserve v7 precedence");
		for (var type : java.util.List.of(InvalidTools.class, Unnamed.class)) {
			try { new PlaceContextApp("report").register(type).manifest(); }
			catch (IllegalArgumentException expected) { continue; }
			throw new AssertionError("Must reject invalid binding: " + type);
		}
		try { new PlaceContextApp("report").register(ByKey.class).register(Ungranted.class).manifest(); }
		catch (IllegalArgumentException expected) { return; }
		throw new AssertionError("Step MCP must not add an agent grant");
	}
}
