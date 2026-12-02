package io.placecontext.sdk;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import java.util.*;

final class AgentProfiles {
	private record Profile(Agent definition, ParentAgent parent, ChildAgent[] children) { }

	private final Map<String, Profile> profiles = new LinkedHashMap<>();

	void register(Class<?> type) {
		var agent = type.getAnnotation(Agent.class);
		var parent = type.getAnnotation(ParentAgent.class);
		var children = type.getAnnotationsByType(ChildAgent.class);
		if (agent == null) {
			if (parent != null || children.length != 0)
				throw new IllegalArgumentException("Agent relationships require an @Agent class");
			return;
		}
		if (profiles.putIfAbsent(agent.value(), new Profile(agent, parent, children)) != null)
			throw new IllegalArgumentException("Duplicate agent profile: " + agent.value());
	}

	boolean isEmpty() {
		return profiles.isEmpty();
	}

	void validateStep(JsonObject definition) {
		if (!definition.has("agentKey")) return;
		if (!profiles.containsKey(definition.get("agentKey").getAsString()) || definition.has("agentId")
			|| !definition.get("agentProvider").getAsString().equals("automatic"))
			throw new IllegalArgumentException("AgentKey requires an automatic agent step, an agent profile defined in this package and no AgentId");
		if (definition.has("mcp")) {
			var connection = definition.getAsJsonObject("mcp").get("connectionId").getAsString();
			var agent = profiles.get(definition.get("agentKey").getAsString()).definition();
			if (Arrays.stream(agent.mcpConnectionIds()).noneMatch(connection::equalsIgnoreCase))
				throw new IllegalArgumentException("Step MCP connection must already be granted on its agent profile");
		}
	}

	JsonArray manifest() {
		Map<String, String> parents = new HashMap<>();
		profiles.forEach((key, profile) -> {
			if (profile.parent() != null) link(parents, key, profile.parent().value());
			for (var child : profile.children()) link(parents, child.value(), key);
		});
		for (var key : parents.keySet()) {
			Set<String> visited = new HashSet<>();
			for (String current = key; current != null; current = parents.get(current)) {
				if (!visited.add(current))
					throw new IllegalArgumentException("Agent parent relationships cannot contain cycles");
			}
		}

		JsonArray agents = new JsonArray();
		profiles.forEach((key, profile) -> {
			var agent = profile.definition();
			var definition = new JsonObject();
			definition.addProperty("key", key);
			definition.addProperty("name", agent.name().isEmpty() ? key : agent.name());
			definition.addProperty("instructions", agent.instructions());
			definition.addProperty("parentKey", parents.get(key));
			definition.addProperty("modelConnectionId", optional(agent.modelConnectionId()));
			definition.addProperty("model", optional(agent.model()));
			definition.addProperty("workflowAccess", agent.workflowAccess());
			definition.addProperty("tableAccess", agent.tableAccess());
			definition.addProperty("sourceAccess", agent.sourceAccess());
			definition.addProperty("artifactAccess", agent.artifactAccess());
			definition.add("workflowKeys", strings(agent.workflowKeys()));
			definition.add("mcpConnectionIds", strings(agent.mcpConnectionIds()));
			definition.add("sourceCapabilities", strings(agent.sourceCapabilities()));
			agents.add(definition);
		});
		return agents;
	}

	private void link(Map<String, String> parents, String child, String parent) {
		if (!profiles.containsKey(child) || !profiles.containsKey(parent))
			throw new IllegalArgumentException("Agent relationships must reference profiles declared in this SDK package");
		var previous = parents.putIfAbsent(child, parent);
		if (previous != null && !previous.equals(parent))
			throw new IllegalArgumentException("Conflicting parents for '" + child + "'");
	}

	private static String optional(String value) {
		return value.isEmpty() ? null : value;
	}

	private static JsonArray strings(String[] values) {
		var result = new JsonArray();
		for (var value : values) result.add(value);
		return result;
	}
}
