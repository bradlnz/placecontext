package io.placecontext.sdk;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.sun.net.httpserver.HttpServer;
import java.io.ByteArrayOutputStream;
import java.io.PrintStream;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicReference;

/** Executable SDK contract test; does not need a test framework or a running server. */
public final class AgentProfilesContract {
	private static final String CONNECTION = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

	@Agent(value = "reviewer", name = "Reviewer", instructions = "Review findings", modelConnectionId = CONNECTION,
		model = "example", workflowAccess = "run", tableAccess = "read", sourceAccess = "read", artifactAccess = "read",
		workflowKeys = {"report"}, mcpConnectionIds = {CONNECTION}, sourceCapabilities = {"metadata"})
	@ChildAgent("researcher")
	@ChildAgent("summarizer")
	static final class Reviewer { }

	@Agent("researcher")
	@ParentAgent("reviewer")
	static final class Researcher { }

	@Agent("summarizer")
	static final class Summarizer { }

	@Agent("other")
	@ChildAgent("researcher")
	static final class Other { }

	@Agent("cycle")
	@ParentAgent("cycle")
	static final class Cycle { }

	@ParentAgent("reviewer")
	static final class Unannotated { }

	@Workflow("report")
	public static final class Report {
		@Step(key = "review", nextStep = "summarize")
		@AgentInTheLoop(value = "review_report", instructions = "Review", responseField = "review",
			agentKey = "reviewer")
		public static void review() { }

		@Step(key = "summarize")
		@AgentTask(value = "summarize_report", instructions = "Summarize", responseField = "summary",
			connectionId = CONNECTION, model = "example", agentKey = "summarizer")
		public static void summarize() { }
	}

	@Workflow("invalid")
	public static final class External {
		@Step(1)
		@AgentInTheLoop(value = "review", instructions = "Review", responseField = "review", provider = "external",
			agentKey = "researcher")
		public static void review() { }
	}

	@Workflow("invalid")
	public static final class BothReferences {
		@Step(1)
		@AgentInTheLoop(value = "review", instructions = "Review", responseField = "review",
			agentId = CONNECTION, agentKey = "researcher")
		public static void review() { }
	}

	public static void main(String[] args) throws Exception {
		var app = new PlaceContextApp("agent-contract")
			.register(Researcher.class).register(Summarizer.class).register(Reviewer.class).register(Report.class);
		JsonObject manifest = cliManifest(app);
		require(manifest.get("version").getAsInt() == 7, "Expected manifest v7");
		var agents = manifest.getAsJsonArray("agents");
		require(agents.size() == 3, "Expected three agents");
		var reviewer = agents.get(2).getAsJsonObject();
		require(reviewer.get("parentKey").isJsonNull(), "Expected no parent");
		require(reviewer.get("name").getAsString().equals("Reviewer"), "Expected display name");
		require(reviewer.get("instructions").getAsString().equals("Review findings"), "Expected instructions");
		require(reviewer.get("modelConnectionId").getAsString().equals(CONNECTION), "Expected model connection");
		require(reviewer.get("model").getAsString().equals("example"), "Expected model");
		require(reviewer.get("workflowKeys").toString().equals("[\"report\"]"), "Expected workflow allowlist");
		require(reviewer.get("mcpConnectionIds").getAsJsonArray().get(0).getAsString().equals(CONNECTION),
			"Expected explicit MCP connection");
		require(reviewer.get("sourceCapabilities").toString().equals("[\"metadata\"]"), "Expected explicit source grants");

		for (int i = 0; i < 2; i++) {
			var agent = agents.get(i).getAsJsonObject();
			require(agent.get("name").equals(agent.get("key")), "Expected profile key as default name");
			require(agent.get("parentKey").getAsString().equals("reviewer"), "Expected explicit relationship");
			require(agent.get("model").isJsonNull() && agent.get("modelConnectionId").isJsonNull(),
				"Model must not be inherited");
			for (var field : new String[] {"workflowAccess", "tableAccess", "sourceAccess", "artifactAccess"})
				require(agent.get(field).getAsString().equals("none"), "Access must not be inherited: " + field);
			for (var field : new String[] {"workflowKeys", "mcpConnectionIds", "sourceCapabilities"})
				require(agent.getAsJsonArray(field).isEmpty(), "Allowlist must not be inherited: " + field);
		}

		var steps = manifest.getAsJsonArray("workflows").get(0).getAsJsonObject().getAsJsonArray("steps");
		require(steps.get(0).getAsJsonObject().get("agentKey").getAsString().equals("reviewer"), "Expected review profile");
		require(steps.get(1).getAsJsonObject().get("agentKey").getAsString().equals("summarizer"), "Expected task profile");
		require(steps.asList().stream().noneMatch(step -> step.getAsJsonObject().has("agentId")), "Do not emit agent IDs");
		verifySync(app, manifest);

		var legacy = new PlaceContextApp("legacy").manifest();
		require(legacy.get("version").getAsInt() == 1 && !legacy.has("agents"), "Do not raise legacy manifest version");
		invalid("Duplicate agent profile", () -> app.register(Reviewer.class));
		invalid("this SDK package", () -> new PlaceContextApp("missing").register(Researcher.class).manifest());
		invalid("Conflicting parents", () -> app.register(Other.class).manifest());
		invalid("cannot contain cycles", () -> new PlaceContextApp("cycle").register(Cycle.class).manifest());
		invalid("require an @Agent", () -> new PlaceContextApp("unannotated").register(Unannotated.class));
		invalid("automatic agent step", () -> new PlaceContextApp("missing").register(Report.class).manifest());
		invalid("automatic agent step", () -> new PlaceContextApp("external")
			.register(Researcher.class).register(External.class).manifest());
		invalid("no AgentId", () -> new PlaceContextApp("both")
			.register(Researcher.class).register(BothReferences.class).manifest());
	}

	private static JsonObject cliManifest(PlaceContextApp app) throws Exception {
		var output = new ByteArrayOutputStream();
		var previous = System.out;
		try (var capture = new PrintStream(output, true, StandardCharsets.UTF_8)) {
			System.setOut(capture);
			app.run(new String[] {"manifest"});
		} finally {
			System.setOut(previous);
		}
		return JsonParser.parseString(output.toString(StandardCharsets.UTF_8)).getAsJsonObject();
	}

	private static void verifySync(PlaceContextApp app, JsonObject expected) throws Exception {
		var project = UUID.randomUUID();
		var payload = new AtomicReference<JsonObject>();
		var server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
		server.createContext("/api/v1/projects/" + project + "/code/sync", request -> {
			try (request) {
				payload.set(JsonParser.parseString(new String(request.getRequestBody().readAllBytes(), StandardCharsets.UTF_8))
					.getAsJsonObject());
				byte[] response = "{}".getBytes(StandardCharsets.UTF_8);
				request.sendResponseHeaders(200, response.length);
				request.getResponseBody().write(response);
			}
		});
		server.start();
		try {
			app.connect("http://127.0.0.1:" + server.getAddress().getPort(), project, "test-key").sync(false);
			require(expected.equals(payload.get()), "Sync must send the same manifest as the CLI");
		} finally {
			server.stop(0);
		}
	}

	@FunctionalInterface
	private interface CheckedAction {
		void run() throws Exception;
	}

	private static void invalid(String expected, CheckedAction action) throws Exception {
		try {
			action.run();
		} catch (IllegalArgumentException error) {
			require(error.getMessage().contains(expected), "Unexpected error: " + error.getMessage());
			return;
		}
		throw new AssertionError("Expected validation error: " + expected);
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}
}
