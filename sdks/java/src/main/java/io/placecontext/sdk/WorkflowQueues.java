package io.placecontext.sdk;

import com.google.gson.Gson;
import com.google.gson.JsonArray;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;
import java.util.regex.Pattern;

final class WorkflowQueues {
	static final int MANIFEST_VERSION = 5;
	private static final Pattern KEY = Pattern.compile("[A-Za-z][A-Za-z0-9_.-]{0,119}");
	private static final int MAX_QUEUES = 100;

	private record Definition(String key, String workflow, String name, boolean enabled, int messageTtlSeconds,
		int receiptRetentionDays, int maxAttempts, int retryDelaySeconds, int deliveryDelaySeconds) { }

	private final Map<String, Definition> definitions = new LinkedHashMap<>();

	void register(Class<?> type) {
		for (var queue : type.getAnnotationsByType(WorkflowQueue.class)) {
			var key = queue.value();
			var workflow = queue.workflow();
			var name = queue.name().isEmpty() ? key : queue.name().strip();

			if (!KEY.matcher(key).matches())
				throw new IllegalArgumentException("Queue keys must start with a letter and contain up to 120 letters, digits, dots, underscores or hyphens");
			if (!KEY.matcher(workflow).matches())
				throw new IllegalArgumentException("Queue workflow must be a valid workflow key");
			if (name.isEmpty() || name.length() > 120)
				throw new IllegalArgumentException("Queue name must contain 1–120 characters");
			if (definitions.containsKey(key))
				throw new IllegalArgumentException("Duplicate queue: " + key);
			if (definitions.size() == MAX_QUEUES)
				throw new IllegalArgumentException("An SDK package supports up to 100 queue definitions");

			requireRange("Message TTL in seconds", queue.messageTtlSeconds(), 1, 604_800);
			requireRange("Receipt retention in days", queue.receiptRetentionDays(), 1, 365);
			requireRange("Maximum attempts", queue.maxAttempts(), 1, 10);
			requireRange("Retry delay in seconds", queue.retryDelaySeconds(), 1, 86_400);
			requireRange("Delivery delay in seconds", queue.deliveryDelaySeconds(), 0, 604_800);

			definitions.put(key, new Definition(key, workflow, name, queue.enabled(), queue.messageTtlSeconds(),
				queue.receiptRetentionDays(), queue.maxAttempts(), queue.retryDelaySeconds(), queue.deliveryDelaySeconds()));
		}
	}

	boolean isEmpty() {
		return definitions.isEmpty();
	}

	JsonArray manifest(Set<String> workflows, Gson gson) {
		Set<String> names = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
		var queues = new JsonArray();
		for (var queue : definitions.values()) {
			if (!workflows.contains(queue.workflow()))
				throw new IllegalArgumentException("Each queue must target a workflow declared in this manifest: " + queue.workflow());
			if (!names.add(queue.name()))
				throw new IllegalArgumentException("Queue names must be unique within the manifest: " + queue.name());
			queues.add(gson.toJsonTree(queue));
		}
		return queues;
	}

	private static void requireRange(String label, int value, int minimum, int maximum) {
		if (value < minimum || value > maximum)
			throw new IllegalArgumentException(label + " must be between " + minimum + " and " + maximum);
	}
}
