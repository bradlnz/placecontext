package io.placecontext.sdk;

import com.google.gson.JsonParser;
import java.io.ByteArrayOutputStream;
import java.io.PrintStream;
import java.nio.charset.StandardCharsets;
import java.util.Set;

/** Executable contract for queue authoring with the packaged SDK. */
public final class WorkflowQueuesContract {
	@WorkflowQueue(value = "inbox", workflow = "orders")
	@WorkflowQueue(value = "priority", workflow = "orders", name = " Priority orders ", enabled = true,
		messageTtlSeconds = 600, receiptRetentionDays = 10, maxAttempts = 4, retryDelaySeconds = 20,
		deliveryDelaySeconds = 30)
	static final class Queues { }

	@Workflow("orders")
	public static final class Orders {
		@HumanInTheLoop(value = "approve", instructions = "Approve an order", responseField = "approval")
		@Step(key = "approval", responseTimeoutSeconds = 60)
		public static void approve() { }
	}

	@Agent("reviewer")
	static final class Reviewer { }

	@WorkflowQueue(value = "dupe", workflow = "orders", name = "INBOX")
	static final class DuplicateName { }

	@WorkflowQueue(value = "$wrong", workflow = "orders")
	static final class InvalidKey { }

	@WorkflowQueue(value = "invalid", workflow = "orders", name = "  ")
	static final class BlankName { }

	@WorkflowQueue(value = "invalid", workflow = "orders", messageTtlSeconds = 0)
	static final class InvalidTtl { }

	@WorkflowQueue(value = "invalid", workflow = "orders", receiptRetentionDays = 366)
	static final class InvalidRetention { }

	@WorkflowQueue(value = "invalid", workflow = "orders", maxAttempts = 11)
	static final class InvalidAttempts { }

	@WorkflowQueue(value = "invalid", workflow = "orders", retryDelaySeconds = 0)
	static final class InvalidRetryDelay { }

	@WorkflowQueue(value = "invalid", workflow = "orders", deliveryDelaySeconds = 604_801)
	static final class InvalidDeliveryDelay { }

	public static void main(String[] args) throws Exception {
		var app = new PlaceContextApp("queue-contract").register(Queues.class).register(Orders.class);
		var output = new ByteArrayOutputStream();
		var previous = System.out;
		try (var capture = new PrintStream(output, true, StandardCharsets.UTF_8)) {
			System.setOut(capture);
			app.run(new String[] {"manifest"});
		} finally {
			System.setOut(previous);
		}
		var manifest = JsonParser.parseString(output.toString(StandardCharsets.UTF_8)).getAsJsonObject();
		require(manifest.get("version").getAsInt() == 5, "Queues require a minimum manifest version of 5");
		var queues = manifest.getAsJsonArray("queues");
		require(queues.size() == 2, "Repeatable queue annotations must each emit a definition");
		var defaults = queues.get(0).getAsJsonObject();
		require(defaults.keySet().equals(Set.of("key", "workflow", "name", "enabled", "messageTtlSeconds",
			"receiptRetentionDays", "maxAttempts", "retryDelaySeconds", "deliveryDelaySeconds")), "Unexpected queue fields");
		require(defaults.get("key").getAsString().equals("inbox") && defaults.get("name").getAsString().equals("inbox")
			&& defaults.get("workflow").getAsString().equals("orders") && !defaults.get("enabled").getAsBoolean(),
			"Default name must match the key and the queue must be disabled");
		require(defaults.get("messageTtlSeconds").getAsInt() == 86_400 && defaults.get("receiptRetentionDays").getAsInt() == 30
			&& defaults.get("maxAttempts").getAsInt() == 3 && defaults.get("retryDelaySeconds").getAsInt() == 3
			&& defaults.get("deliveryDelaySeconds").getAsInt() == 0, "Unexpected server queue defaults");
		var priority = queues.get(1).getAsJsonObject();
		require(priority.get("name").getAsString().equals("Priority orders") && priority.get("enabled").getAsBoolean()
			&& priority.get("messageTtlSeconds").getAsInt() == 600 && priority.get("receiptRetentionDays").getAsInt() == 10
			&& priority.get("maxAttempts").getAsInt() == 4 && priority.get("retryDelaySeconds").getAsInt() == 20
			&& priority.get("deliveryDelaySeconds").getAsInt() == 30, "Explicit queue settings must be preserved");
		var v7 = app.register(Reviewer.class).manifest();
		require(v7.get("version").getAsInt() == 7 && v7.has("agents") && v7.get("queues").equals(queues),
			"Agent declarations must preserve queue definitions and use manifest v7");
		var legacy = new PlaceContextApp("only-workflows").register(Orders.class).manifest();
		require(legacy.get("version").getAsInt() == 4 && !legacy.has("queues"), "Do not raise the version without queues");

		invalid("Duplicate queue", () -> app.register(Queues.class));
		invalid("names must be unique", () -> app.register(DuplicateName.class).manifest());
		invalid("workflow declared", () -> new PlaceContextApp("missing").register(Queues.class).manifest());
		for (var entry : java.util.Map.of(InvalidKey.class, "Queue keys", BlankName.class, "Queue name",
			InvalidTtl.class, "Message TTL", InvalidRetention.class, "Receipt retention", InvalidAttempts.class, "Maximum attempts",
			InvalidRetryDelay.class, "Retry delay", InvalidDeliveryDelay.class, "Delivery delay").entrySet())
			invalid(entry.getValue(), () -> new PlaceContextApp("invalid").register(entry.getKey()));
	}

	@FunctionalInterface
	private interface Action {
		void run() throws Exception;
	}

	private static void invalid(String message, Action action) throws Exception {
		try {
			action.run();
		} catch (IllegalArgumentException error) {
			require(error.getMessage().contains(message), "Unexpected error: " + error.getMessage());
			return;
		}
		throw new AssertionError("Expected validation error: " + message);
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}
}
