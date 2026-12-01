package io.placecontext.sdk;

import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import java.io.IOException;
import java.math.BigDecimal;
import java.math.BigInteger;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;

/** Scoped access to server-approved project queries during one connected job invocation. */
public final class SdkInvocationContext {
	@FunctionalInterface
	interface Query {
		CompletableFuture<SdkDataQueryResult> start(String name, JsonObject parameters);
	}

	private final Query query;
	private final CancellationToken cancellation;
	private final Set<CompletableFuture<SdkDataQueryResult>> pending = new HashSet<>();
	private boolean finished;

	SdkInvocationContext(Query query, CancellationToken cancellation) {
		this.query = query;
		this.cancellation = cancellation;
	}

	public SdkDataQueryResult queryData(String name) throws IOException, InterruptedException {
		return queryData(name, null);
	}

	/** Reads a named saved query with scalar parameters, not SQL. */
	public SdkDataQueryResult queryData(String name, Map<String, ?> parameters) throws IOException, InterruptedException {
		if (name == null || name.isBlank()) throw new IllegalArgumentException("A saved query name is required");
		JsonObject values = scalarParameters(parameters);
		CompletableFuture<SdkDataQueryResult> operation;
		synchronized (this) {
			cancellation.throwIfCancellationRequested();
			ensureActive();
			operation = query.start(name, values);
			pending.add(operation);
		}
		try {
			var result = operation.get();
			synchronized (this) {
				cancellation.throwIfCancellationRequested();
				ensureActive();
				return result;
			}
		} catch (InterruptedException error) {
			operation.cancel(true);
			throw error;
		} catch (ExecutionException error) {
			synchronized (this) {
				cancellation.throwIfCancellationRequested();
				ensureActive();
			}
			if (error.getCause() instanceof SdkDataQueryException denied) throw denied;
			throw new IOException("The saved query was unavailable for this SDK invocation.");
		} finally {
			synchronized (this) {
				pending.remove(operation);
			}
		}
	}

	synchronized void complete() {
		finished = true;
		pending.forEach(operation -> operation.cancel(true));
		pending.clear();
	}

	private void ensureActive() {
		if (finished) throw new IllegalStateException("The SDK invocation is no longer active");
	}

	private static JsonObject scalarParameters(Map<String, ?> parameters) {
		if (parameters == null) return null;
		var result = new JsonObject();
		parameters.forEach((key, value) -> {
			if (key == null) throw new IllegalArgumentException("Saved query parameter names cannot be null");
			if (value == null) result.add(key, JsonNull.INSTANCE);
			else if (value instanceof String text) result.addProperty(key, text);
			else if (value instanceof Boolean flag) result.addProperty(key, flag);
			else if (value instanceof Number number && isJsonNumber(number)) result.addProperty(key, number);
			else throw new IllegalArgumentException("Saved query parameters must be strings, finite numbers, booleans or null");
		});
		return result;
	}

	private static boolean isJsonNumber(Number number) {
		return number instanceof Byte || number instanceof Short || number instanceof Integer || number instanceof Long
			|| number.getClass() == BigInteger.class || number.getClass() == BigDecimal.class
			|| number instanceof Float single && Float.isFinite(single)
			|| number instanceof Double decimal && Double.isFinite(decimal);
	}
}
