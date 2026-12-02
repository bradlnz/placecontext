package io.placecontext.sdk;

public final class NestedWorkflowsContract {
	@Workflow("orders")
	public static final class Parent {
		@SubWorkflow(value = "orders-nested-action", childWorkflow = "review-details")
		@Step(key = "check")
		public static void check() { throw new AssertionError("Declaration only"); }
	}

	@Workflow("review-details")
	public static final class Child {
		@Job("prepare-details")
		@Step(key = "prepare")
		public static String prepare() { return "checked"; }
	}

	public static void main(String[] args) throws Exception {
		var simple = new PlaceContextApp("orders").register(Child.class).manifest();
		require(simple.get("version").getAsInt() == 2, "Existing manifest version");
		var app = new PlaceContextApp("orders").register(Parent.class);
		try {
			app.manifest();
			throw new AssertionError("Undeclared child accepted");
		} catch (IllegalArgumentException expected) { }
		var manifest = app.register(Child.class).manifest();
		require(manifest.get("version").getAsInt() == 8, "Nested manifest version");
		var parent = manifest.getAsJsonArray("workflows").asList().stream().map(value -> value.getAsJsonObject())
			.filter(workflow -> workflow.get("key").getAsString().equals("orders")).findFirst().orElseThrow();
		var step = parent.getAsJsonArray("steps").get(0).getAsJsonObject();
		require(step.get("type").getAsString().equals("subWorkflow")
			&& step.get("childWorkflow").getAsString().equals("review-details")
			&& step.get("key").getAsString().equals("check")
			&& step.get("nextStep").getAsString().equals("$end") && !step.has("job"), "Nested step wire shape");
		require(manifest.getAsJsonArray("jobs").size() == 1, "Sub-workflow marker is not a callable job");
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}
}
