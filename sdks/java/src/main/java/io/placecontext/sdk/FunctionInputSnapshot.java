package io.placecontext.sdk;

import com.google.gson.JsonObject;

final class FunctionInputSnapshot implements FunctionInput {
	private final JsonObject snapshot;

	FunctionInputSnapshot(JsonObject defaults, JsonObject input) {
		snapshot = defaults.deepCopy();
		input.entrySet().forEach(entry -> snapshot.add(entry.getKey(), entry.getValue().deepCopy()));
	}

	@Override
	public JsonObject data() {
		return snapshot.deepCopy();
	}
}
