package io.placecontext.sdk;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.sun.net.httpserver.HttpServer;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicReference;

/** Executable contract for whole-input binding against the packaged SDK. */
public final class FunctionInputContract {
	private static final String INPUT = """
		{"status":null,"override":{"fresh":true},"extra":{"lines":[1,null]},"input":{"spoofed":true}}
		""";

	public static final class Jobs {
		private FunctionInput retained;

		@Job("inspect")
		public JsonObject inspect(@Input(name = "status", defaultJson = "\"pending\"") String status,
			@Input(name = "config", defaultJson = "{\"mode\":\"default\"}") JsonObject config,
			@Input(name = "override", defaultJson = "{\"stale\":true}") JsonObject override,
			@Input(name = "input", defaultJson = "\"ignored\"") FunctionInput input) {
			require(status == null, "Explicit null must still bind to the ordinary argument");
			require(config.get("mode").getAsString().equals("default"), "Ordinary argument must get the declared default");
			require(override.has("fresh") && !override.has("stale"), "Ordinary argument must use the incoming value");
			retained = input;
			var copy = input.data();
			copy.remove("status");
			copy.getAsJsonObject("config").addProperty("mode", "mutated");
			copy.getAsJsonObject("extra").getAsJsonArray("lines").set(0, null);
			return input.data();
		}

		@Job("empty")
		public JsonObject empty(FunctionInput input) {
			return input.data();
		}
	}

	public static void main(String[] args) throws Exception {
		var jobs = new Jobs();
		var app = new PlaceContextApp("input-contract").register(jobs);
		var manifest = app.manifest();
		var inspect = manifest.getAsJsonArray("jobs").asList().stream().map(item -> item.getAsJsonObject())
			.filter(job -> job.get("key").getAsString().equals("inspect")).findFirst().orElseThrow();
		var names = inspect.getAsJsonArray("parameters").asList().stream()
			.map(param -> param.getAsJsonObject().get("name").getAsString()).toList();
		require(manifest.get("version").getAsInt() == 1 && names.size() == 3
			&& Set.copyOf(names).equals(Set.of("status", "config", "override")), "Whole input must not change the schema");
		require(!inspect.getAsJsonObject("defaults").has("input"), "Whole input must not emit a default");

		var incoming = parse(INPUT);
		var expected = parse(INPUT);
		expected.add("config", parse("{\"mode\":\"default\"}"));
		var local = app.invoke("inspect", incoming, new CancellationToken());
		require(expected.equals(local), "Expected complete effective local input with overrides");
		require(parse(INPUT).equals(incoming), "Mutating copies must not affect caller input");
		incoming.getAsJsonObject("extra").addProperty("changedAfterBinding", true);
		require(expected.equals(jobs.retained.data()), "Input must be snapshotted, not a view of caller data");
		require(new JsonObject().equals(app.invoke("empty", new JsonObject(), new CancellationToken())),
			"An empty object is valid");
		verifyWorker(app, expected);
	}

	private static void verifyWorker(PlaceContextApp app, JsonObject expected) throws Exception {
		var project = UUID.randomUUID();
		var completed = new AtomicReference<JsonObject>();
		var server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
		server.createContext("/api/v1/projects/" + project + "/", request -> {
			try (request) {
				var path = request.getRequestURI().getPath();
				var status = 200;
				var result = "{}";
				if (path.endsWith("/sdk/claim")) {
					result = """
						{"work":{"id":"synthetic-id","lease":"synthetic-lease","function":"inspect","input":%s}}
						""".formatted(INPUT);
				} else if (path.endsWith("/sdk/complete")) {
					completed.set(parse(new String(request.getRequestBody().readAllBytes(), StandardCharsets.UTF_8)));
				} else if (!path.endsWith("/code/sync")) {
					status = 404;
				}
				byte[] response = result.getBytes(StandardCharsets.UTF_8);
				request.sendResponseHeaders(status, response.length);
				request.getResponseBody().write(response);
			}
		});
		server.start();
		try {
			app.connect("http://127.0.0.1:" + server.getAddress().getPort(), project, "synthetic-test-key").serve(true);
			require(completed.get() != null && expected.equals(completed.get().getAsJsonObject("output")),
				"A connected job must see the same effective data without transport fields");
		} finally {
			server.stop(0);
		}
	}

	private static JsonObject parse(String json) {
		return JsonParser.parseString(json).getAsJsonObject();
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}
}
