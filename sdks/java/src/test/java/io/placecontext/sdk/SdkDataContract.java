package io.placecontext.sdk;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicReference;

/** Executable contract test against the connected worker entry point. */
public final class SdkDataContract {
	private static final String CREDENTIAL = "synthetic-worker-key";
	private static final String LEASE = "90e00000-0000-0000-0000-000000000001";
	private static final String INVOCATION = "90e00000-0000-0000-0000-000000000002";
	private static final String PRIVATE_ERROR = "credential and database details should not reach the handler";

	public static final class Jobs {
		private SdkInvocationContext context;
		private final CountDownLatch cancelledQuery = new CountDownLatch(1);
		private final AtomicReference<Throwable> queryFailure = new AtomicReference<>();

		@Job("read")
		public SdkDataQueryResult read(String address, SdkInvocationContext data, CancellationToken cancellation)
			throws Exception {
			context = data;
			cancellation.throwIfCancellationRequested();
			try {
				data.queryData("site-address", Map.of("invalid", List.of(1)));
				throw new AssertionError("Expected scalar validation");
			} catch (IllegalArgumentException expected) { }
			try {
				data.queryData("site-address", Map.of("invalid", Double.POSITIVE_INFINITY));
				throw new AssertionError("Expected finite scalar validation");
			} catch (IllegalArgumentException expected) { }
			var values = new HashMap<String, Object>();
			values.put("address", address);
			values.put("limit", 3);
			values.put("enabled", true);
			values.put("optional", null);
			return data.queryData("site-address", values);
		}

		@Job("denied")
		public void denied(SdkInvocationContext data) throws Exception {
			try {
				data.queryData("site-address");
				throw new AssertionError("Expected a denied saved query");
			} catch (SdkDataQueryException error) {
				require(error.statusCode() == 403, "Retain HTTP status");
				require(error.getCause() == null && !error.toString().contains(PRIVATE_ERROR), "Do not expose error details");
				throw error;
			}
		}

		@Job("cancelled")
		public CompletableFuture<Void> cancelled(SdkInvocationContext data) {
			context = data;
			return CompletableFuture.runAsync(() -> {
				try {
					data.queryData("site-address");
					queryFailure.set(new AssertionError("Expected cancellation"));
				} catch (Exception error) {
					queryFailure.set(error);
				} finally {
					cancelledQuery.countDown();
				}
			});
		}
	}

	public static void main(String[] args) throws Exception {
		verifyRead();
		verifyDenial();
		verifyCancellation();
	}

	private static void verifyRead() throws Exception {
		try (var worker = new Worker("read")) {
			var manifest = worker.app.manifest();
			var parameters = manifest.getAsJsonArray("jobs").asList().stream()
				.map(entry -> entry.getAsJsonObject()).filter(job -> job.get("key").getAsString().equals("read"))
				.findFirst().orElseThrow().getAsJsonArray("parameters");
			require(manifest.get("version").getAsInt() == 1, "Injected context must not raise the manifest version");
			require(parameters.size() == 1 && parameters.get(0).getAsJsonObject().get("name").getAsString().equals("address"),
				"Exclude context and token from workflow inputs");
			try {
				var input = JsonParser.parseString("{\"address\":\"Test\",\"data\":{}}").getAsJsonObject();
				worker.app.invoke("read", input, new CancellationToken());
				throw new AssertionError("Expected local invocation to be unavailable");
			} catch (IllegalStateException expected) {
				require(expected.getMessage().contains("connected worker"), "Local JSON cannot supply an invocation context");
			}
			worker.serve();
			var request = worker.query.get();
			require(request.keySet().equals(Set.of("id", "lease", "queryName", "parameters")), "Unexpected query wire fields");
			require(request.get("queryName").getAsString().equals("site-address"), "Wrong saved query");
			var values = request.getAsJsonObject("parameters");
			require(values.get("address").getAsString().equals("Test") && values.get("limit").getAsInt() == 3
				&& values.get("enabled").getAsBoolean() && values.get("optional").isJsonNull(), "Preserve scalar parameters");
			var result = worker.complete.get().getAsJsonObject("output");
			require(result.getAsJsonArray("columns").get(0).getAsString().equals("address")
				&& result.getAsJsonArray("rows").get(0).getAsJsonArray().get(1).isJsonNull()
				&& result.get("truncated").getAsBoolean(), "Preserve result columns, nullable text cells and truncation");
			try {
				worker.jobs.context.queryData("site-address");
				throw new AssertionError("Retained context cannot be reused");
			} catch (IllegalStateException expected) {
				require(expected.getMessage().contains("no longer active"), "Retained context must be closed");
			}
		}
	}

	private static void verifyDenial() throws Exception {
		try (var worker = new Worker("denied")) {
			worker.serve();
			var message = worker.complete.get().get("error").getAsString();
			require(message.contains("saved query was unavailable") && !message.contains(PRIVATE_ERROR), "Denial must be sanitized");
			require(worker.query.get().get("parameters").isJsonNull(), "No parameters should be encoded as null");
		}
	}

	private static void verifyCancellation() throws Exception {
		try (var worker = new Worker("cancelled")) {
			worker.serve();
			require(worker.jobs.cancelledQuery.await(3, TimeUnit.SECONDS), "Heartbeat cancellation must unblock the query");
			require(worker.jobs.queryFailure.get() instanceof CancellationException, "Cancelling a lease must cancel its pending query");
			require(worker.complete.get() == null, "Do not complete a lost invocation");
		}
	}

	private static final class Worker implements AutoCloseable {
		private final String function;
		private final UUID project = UUID.randomUUID();
		private final HttpServer server;
		private final ExecutorService handlers = Executors.newCachedThreadPool();
		private final CountDownLatch waitingQuery = new CountDownLatch(1);
		private final CountDownLatch releaseQuery = new CountDownLatch(1);
		private final AtomicReference<JsonObject> query = new AtomicReference<>();
		private final AtomicReference<JsonObject> complete = new AtomicReference<>();
		private final AtomicReference<Throwable> serverFailure = new AtomicReference<>();
		private final Jobs jobs = new Jobs();
		private final PlaceContextApp app;

		Worker(String function) throws IOException {
			this.function = function;
			server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
			server.setExecutor(handlers);
			server.createContext("/api/v1/projects/" + project + "/", this::receive);
			server.start();
			app = new PlaceContextApp("query-contract").register(jobs)
				.connect("http://127.0.0.1:" + server.getAddress().getPort(), project, CREDENTIAL);
		}

		void serve() throws Exception {
			app.serve(true);
			require(serverFailure.get() == null, "Mock server failure: " + serverFailure.get());
			require(query.get() != null, "Expected a connected saved query");
		}

		private void receive(HttpExchange exchange) throws IOException {
			try (exchange) {
				try {
					require(exchange.getRequestMethod().equals("POST"), "Expected POST");
					require(("Bearer " + CREDENTIAL).equals(exchange.getRequestHeaders().getFirst("Authorization")),
						"Transport must authenticate as the connected worker");
					String path = exchange.getRequestURI().getPath().substring(("/api/v1/projects/" + project + "/").length());
					var payload = JsonParser.parseString(new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8))
						.getAsJsonObject();
					switch (path) {
						case "code/sync" -> reply(exchange, 200, "{}");
						case "sdk/claim" -> reply(exchange, 200, """
							{"work":{"id":"%s","lease":"%s","function":"%s","input":{"address":"Test"}}}
							""".formatted(INVOCATION, LEASE, function));
						case "sdk/data/query" -> receiveQuery(exchange, payload);
						case "sdk/heartbeat" -> {
							require(waitingQuery.await(2, TimeUnit.SECONDS), "Expected a live query before cancellation");
							reply(exchange, 409, "{}");
						}
						case "sdk/complete" -> {
							complete.set(payload);
							reply(exchange, 200, "{}");
						}
						default -> throw new AssertionError("Unexpected route: " + path);
					}
				} catch (Throwable error) {
					serverFailure.set(error);
					reply(exchange, 500, "{}");
				}
			}
		}

		private void receiveQuery(HttpExchange exchange, JsonObject payload) throws Exception {
			require(query.compareAndSet(null, payload), "Only a valid scalar query should be sent");
			require(payload.get("id").getAsString().equals(INVOCATION) && payload.get("lease").getAsString().equals(LEASE),
				"Query must use the exclusively claimed invocation and lease");
			switch (function) {
				case "denied" -> reply(exchange, 403, PRIVATE_ERROR);
				case "cancelled" -> {
					waitingQuery.countDown();
					releaseQuery.await(10, TimeUnit.SECONDS);
				}
				default -> reply(exchange, 200, """
					{"columns":["address","zone"],"rows":[["Test",null]],"truncated":true}
					""");
			}
		}

		@Override
		public void close() {
			releaseQuery.countDown();
			server.stop(0);
			handlers.shutdownNow();
		}
	}

	private static void reply(HttpExchange exchange, int status, String body) throws IOException {
		byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
		exchange.sendResponseHeaders(status, bytes.length);
		exchange.getResponseBody().write(bytes);
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}
}
