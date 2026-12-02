package io.placecontext.sdk;

import com.google.gson.*;
import java.io.IOException;
import java.lang.reflect.*;
import java.net.URI;
import java.net.http.*;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicReference;

public final class PlaceContextApp {
    private record Placement(String key, String workflow, Step step) { }
    private final List<Placement> placements = new ArrayList<>();
    private record Function(Method method, Object target, JsonObject definition) { }
    private final String packageName;
    private final Gson gson = new GsonBuilder().serializeNulls().create();
    private final HttpClient http = HttpClient.newBuilder().followRedirects(HttpClient.Redirect.NEVER)
        .connectTimeout(Duration.ofSeconds(10)).build();
    private final Map<String, Function> jobs = new LinkedHashMap<>();
    private final Map<String, Function> workflows = new LinkedHashMap<>();
    private final Map<String, JsonObject> steps = new LinkedHashMap<>();
	private final AgentProfiles agents = new AgentProfiles();
	private final WorkflowQueues queues = new WorkflowQueues();
	private volatile Config config;

    public PlaceContextApp(String packageName) { this.packageName = Objects.requireNonNull(packageName); }

    public PlaceContextApp connect(String url, UUID projectId, String apiKey) {
		config = new Config(url.replaceAll("/+$", ""), projectId, apiKey);
        return this;
    }

    public PlaceContextApp(String packageName, Config config) {
        this(packageName);
        connect(config.endpoint(), config.projectId(), config.apiKey());
    }

    public JsonObject invokePath(String path, Object input) throws Exception {
        JsonObject payload = new JsonObject(); payload.addProperty("package", packageName); payload.addProperty("path", path);
        payload.add("input", gson.toJsonTree(input)); return post("code/invoke", payload);
    }

    public JsonObject cancel(JsonObject run) throws Exception { return post("code/cancel", run); }
    public JsonObject getRun(JsonObject run) throws Exception { return post("code/status", run); }

    public PlaceContextApp register(Class<?> type) { return register(type, null); }
    public PlaceContextApp register(Object target) { return register(target.getClass(), target); }

    private PlaceContextApp register(Class<?> type, Object target) {
		agents.register(type);
		queues.register(type);
        Workflow workflow = type.getAnnotation(Workflow.class);
        if (workflow != null) {
            add(workflow.value(), null);
            workflows.put(workflow.value(), new Function(null, null, named(workflow.value(), workflow.name(), workflow.description())));
        }
        for (Method method : type.getMethods()) {
            Job job = method.getAnnotation(Job.class);
            HumanInTheLoop human = method.getAnnotation(HumanInTheLoop.class);
            AgentInTheLoop agent = method.getAnnotation(AgentInTheLoop.class);
            AgentTask task = method.getAnnotation(AgentTask.class);
			SubWorkflow nested = method.getAnnotation(SubWorkflow.class);
            int count = (job != null ? 1 : 0) + (human != null ? 1 : 0)
                + (agent != null ? 1 : 0) + (task != null ? 1 : 0) + (nested != null ? 1 : 0);
			var routing = method.getAnnotationsByType(Step.class);
            if (count == 0) {
                if (routing.length != 0) throw new IllegalArgumentException("Steps require a job, human, agent or sub-workflow declaration");
                continue;
            }
            if (count != 1 || (target == null && !Modifier.isStatic(method.getModifiers())) || method.isVarArgs())
                throw new IllegalArgumentException("Methods need one declaration and an instance for non-static methods; varargs are unsupported");
            String key = job != null ? job.value() : human != null ? human.value() : agent != null ? agent.value()
                : task != null ? task.value() : nested.value();
            for (Step step : routing) {
                if (workflow == null) throw new IllegalArgumentException("Step methods require a @Workflow class");
                placements.add(new Placement(key, workflow.value(), step));
            }
            if (job != null) {
                JsonArray parameters = new JsonArray();
                JsonObject defaults = new JsonObject();
                for (Parameter parameter : method.getParameters()) {
					Class<?> parameterType = parameter.getType();
					if (parameterType == PlaceContextEvent.class) {
						PlaceContextEvent.payloadType(parameter.getParameterizedType());
						continue;
					}
					if (parameterType == CancellationToken.class || parameterType == SdkInvocationContext.class) continue;
                    Input input = parameter.getAnnotation(Input.class);
                    String name = parameterName(parameter);
                    JsonObject field = new JsonObject();
                    field.addProperty("name", name);
                    field.addProperty("type", input != null && !input.type().isEmpty() ? input.type() : inputType(parameterType));
                    boolean hasDefault = input != null && !input.defaultJson().isEmpty();
                    field.addProperty("required", !hasDefault && (input == null || input.required()));
                    if (input != null && !input.label().isEmpty()) field.addProperty("label", input.label());
                    if (hasDefault) defaults.add(name, JsonParser.parseString(input.defaultJson()));
                    parameters.add(field);
                }
                JsonObject definition = named(job.value(), job.name(), job.description());
                definition.add("parameters", parameters);
                definition.add("defaults", defaults);
                JsonObject step = new JsonObject(); step.addProperty("type", "job"); step.addProperty("job", job.value());
                add(job.value(), step);
                jobs.put(job.value(), new Function(method, target, definition));
            } else if (human != null) {
                JsonObject step = loop("humanInput", human.instructions(), human.responseField(), "external", "", "", "", "");
                step.addProperty("responseType", human.responseType());
                add(human.value(), step);
            } else if (agent != null) {
                add(agent.value(), loop("agentInput", agent.instructions(), agent.responseField(), agent.provider(), agent.connectionId(), agent.model(), agent.agentId(), agent.agentKey()));
			} else if (nested != null) {
				if (routing.length == 0 || Arrays.stream(routing).anyMatch(step -> step.key().isBlank()))
					throw new IllegalArgumentException("A sub-workflow requires a named step");
				var definition = new JsonObject();
				definition.addProperty("type", "subWorkflow");
				definition.addProperty("childWorkflow", nested.childWorkflow());
				add(nested.value(), definition);
            } else {
				var definition = loop("agentTask", task.instructions(), task.responseField(), "automatic", task.connectionId(), task.model(), task.agentId(), task.agentKey());
				var bindings = task.mcp();
				if (bindings.length > 1) throw new IllegalArgumentException("Only one MCP binding is supported per agent task");
				if (bindings.length == 1) {
					if (routing.length == 0 || Arrays.stream(routing).anyMatch(step -> step.key().isBlank())
						|| (task.agentKey().isEmpty() && !validMcpId(task.agentId())))
						throw new IllegalArgumentException("MCP restrictions require a named agent task with a configured agent");
					if (!validMcpId(task.connectionId()) || task.model().isBlank())
						throw new IllegalArgumentException("An automatic agent task requires a configured model connection and model");
					definition.add("mcp", mcpDefinition(bindings[0]));
				}
				add(task.value(), definition);
            }
        }
        return this;
    }

    private void add(String key, JsonObject step) {
        if (steps.containsKey(key)) throw new IllegalArgumentException("Duplicate declaration: " + key);
        steps.put(key, step);
    }

    private static String parameterName(Parameter parameter) {
        Input input = parameter.getAnnotation(Input.class);
        if (input != null && !input.name().isEmpty()) return input.name();
        if (!parameter.isNamePresent()) throw new IllegalArgumentException("Compile with -parameters or declare @Input(name=...) for " + parameter);
        return parameter.getName();
    }

    private static String inputType(Class<?> type) {
        if (type == String.class || type == char.class || type == Character.class) return "text";
        if (type == boolean.class || type == Boolean.class) return "checkbox";
        if (type == int.class || type == long.class || type == short.class || type == Integer.class || type == Long.class || type == Short.class) return "integer";
        if (type == double.class || type == float.class || Number.class.isAssignableFrom(type)) return "number";
        return "json";
    }

    private static JsonObject named(String key, String name, String description) {
        JsonObject value = new JsonObject(); value.addProperty("key", key); value.addProperty("name", name.isEmpty() ? key : name);
        value.addProperty("description", description.isEmpty() ? null : description); return value;
    }

	private static boolean validMcpId(String id) {
		return id.matches("[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")
			&& !UUID.fromString(id).equals(new UUID(0, 0));
	}

	private static JsonObject mcpDefinition(McpBinding binding) {
		if (!validMcpId(binding.connectionId())) throw new IllegalArgumentException("Choose a configured MCP connection");
		var seen = new HashSet<String>();
		var tools = new JsonArray();
		if (binding.tools().length < 1 || binding.tools().length > 32)
			throw new IllegalArgumentException("Provide 1–32 distinct literal MCP tool names");
		for (var name : binding.tools()) {
			if (!name.matches("[A-Za-z0-9_.-]{1,200}") || !seen.add(name))
				throw new IllegalArgumentException("Provide 1–32 distinct literal MCP tool names");
			tools.add(name);
		}
		var result = new JsonObject();
		result.addProperty("connectionId", UUID.fromString(binding.connectionId()).toString());
		result.add("tools", tools);
		return result;
	}

    private static JsonObject loop(String type, String instructions, String field, String provider, String connection, String model, String agentId, String agentKey) {
        JsonObject value = new JsonObject(); value.addProperty("type", type); value.addProperty("instructions", instructions);
        value.addProperty("responseField", field); value.addProperty("agentProvider", provider);
        if (!connection.isEmpty()) value.addProperty("connectionId", connection);
        if (!model.isEmpty()) value.addProperty("model", model);
		if (!agentId.isEmpty()) value.addProperty("agentId", agentId);
		if (!agentKey.isEmpty()) value.addProperty("agentKey", agentKey);
        return value;
    }

    private static Set<String> successors(Step step) {
        Set<String> targets = new HashSet<>();
        for (String target : List.of(step.nextStep(), step.elseStep(), step.onTimeoutStep()))
            if (!target.isEmpty() && !target.equals("$end")) targets.add(target);
        return targets;
    }

    private static List<Placement> orderNamedSteps(List<Placement> placements) {
        Map<String, Placement> byKey = new HashMap<>();
        for (Placement p : placements) {
            Step step = p.step();
            if (step.value() != 0 || !step.key().matches("[A-Za-z][A-Za-z0-9_.-]{0,119}")
                || byKey.putIfAbsent(step.key(), p) != null)
                throw new IllegalArgumentException("Named workflows require every step to have a unique key and no numeric order");
            if (!step.elseStep().isEmpty() && step.when().isBlank())
                throw new IllegalArgumentException("elseStep requires when");
        }
        Map<String, Integer> incoming = new HashMap<>();
        byKey.keySet().forEach(key -> incoming.put(key, 0));
        for (Placement p : placements) {
            for (String target : successors(p.step())) {
                if (!incoming.containsKey(target)) throw new IllegalArgumentException("Unknown next step: " + target);
                incoming.merge(target, 1, Integer::sum);
            }
        }
        Queue<String> ready = new PriorityQueue<>();
        incoming.forEach((key, count) -> { if (count == 0) ready.add(key); });
        if (ready.size() != 1) throw new IllegalArgumentException("Named workflows require one starting step");
        List<Placement> ordered = new ArrayList<>();
        while (!ready.isEmpty()) {
            Placement p = byKey.get(ready.remove());
            ordered.add(p);
            for (String target : successors(p.step())) {
                if (incoming.merge(target, -1, Integer::sum) == 0) ready.add(target);
            }
        }
        if (ordered.size() != placements.size()) throw new IllegalArgumentException("Named workflows cannot contain cycles");
        return ordered;
    }

    public JsonObject manifest() throws ReflectiveOperationException {
		int version = !agents.isEmpty() ? 7
			: placements.stream().anyMatch(p -> p.step().responseTimeoutSeconds() != 0) ? 4
			: placements.stream().anyMatch(p -> p.step().delaySeconds() != 0) ? 3
			: placements.stream().anyMatch(p -> !p.step().key().isEmpty()) ? 2 : 1;
		if (!queues.isEmpty()) version = Math.max(version, WorkflowQueues.MANIFEST_VERSION);
        JsonObject result = new JsonObject(); result.addProperty("version", version); result.addProperty("package", packageName);
        JsonArray jobDefinitions = new JsonArray(); jobs.values().forEach(job -> jobDefinitions.add(job.definition().deepCopy()));
        JsonArray workflowDefinitions = new JsonArray();
        if (placements.stream().anyMatch(p -> !workflows.containsKey(p.workflow())))
            throw new IllegalArgumentException("A step references an undeclared workflow");
        for (Function workflow : workflows.values()) {
            String key = workflow.definition().get("key").getAsString();
            List<Placement> ordered = placements.stream().filter(p -> p.workflow().equals(key)).toList();
            if (ordered.stream().anyMatch(p -> !p.step().key().isEmpty())) {
                ordered = orderNamedSteps(ordered);
            } else {
                if (ordered.isEmpty() || ordered.stream().anyMatch(p -> p.step().value() < 1)
                    || ordered.stream().map(p -> p.step().value()).distinct().count() != ordered.size())
                    throw new IllegalArgumentException("Workflow '" + key + "' requires steps with unique positive orders");
                if (ordered.stream().anyMatch(p -> !p.step().nextStep().isEmpty() || !p.step().elseStep().isEmpty()))
                    throw new IllegalArgumentException("Routing requires a named step");
                ordered = ordered.stream().sorted(Comparator.comparingInt(p -> p.step().value())).toList();
            }
            JsonArray definitions = new JsonArray();
            for (Placement placement : ordered) {
                JsonObject step = steps.get(placement.key()).deepCopy();
				agents.validateStep(step);
				if (step.has("mcp")) version = Math.max(version, 6);
				if (step.get("type").getAsString().equals("subWorkflow")) {
					String child = step.get("childWorkflow").getAsString();
					if (child.isBlank() || child.equals(key) || !workflows.containsKey(child))
						throw new IllegalArgumentException("A sub-workflow must target a different workflow declared in the same package");
					version = 8;
				}
                Step metadata = placement.step();
                if (!metadata.when().isEmpty()) step.addProperty("when", metadata.when());
				if (metadata.delaySeconds() != 0) {
					if (metadata.delaySeconds() < 0 || metadata.key().isEmpty() || !metadata.when().isEmpty())
						throw new IllegalArgumentException("A positive delaySeconds requires a named step without when");
					step.addProperty("delaySeconds", metadata.delaySeconds());
				}
				if (metadata.responseTimeoutSeconds() != 0 || !metadata.onTimeoutStep().isEmpty()) {
					String type = step.get("type").getAsString();
					if (metadata.responseTimeoutSeconds() <= 0 || metadata.key().isEmpty() || metadata.onTimeoutStep().equals("$end")
						|| !(type.equals("humanInput") || (type.equals("agentInput") && step.get("agentProvider").getAsString().equals("external"))))
						throw new IllegalArgumentException("A positive response timeout and optional named timeout route require a named human or external agent step");
					step.addProperty("responseTimeoutSeconds", metadata.responseTimeoutSeconds());
					if (!metadata.onTimeoutStep().isEmpty()) step.addProperty("onTimeoutStep", metadata.onTimeoutStep());
				}
                if (!metadata.key().isEmpty()) {
                    step.addProperty("key", metadata.key());
                    step.addProperty("nextStep", metadata.nextStep().isEmpty() ? "$end" : metadata.nextStep());
                    if (!metadata.when().isBlank())
                        step.addProperty("elseStep", metadata.elseStep().isEmpty() ? "$end" : metadata.elseStep());
                }
                definitions.add(step);
            }
            JsonObject definition = workflow.definition().deepCopy(); definition.add("steps", definitions); workflowDefinitions.add(definition);
        }
        result.add("jobs", jobDefinitions); result.add("workflows", workflowDefinitions);
		if (!agents.isEmpty()) result.add("agents", agents.manifest());
		if (!queues.isEmpty()) result.add("queues", queues.manifest(workflows.keySet(), gson));
		result.addProperty("version", version);
		return result;
    }

    public Object invoke(String key, JsonObject input, CancellationToken cancellation) throws Exception {
		return invoke(key, input, cancellation, null);
	}

	private Object invoke(String key, JsonObject input, CancellationToken cancellation, SdkInvocationContext context) throws Exception {
        Function function = jobs.get(key);
        if (function == null) throw new IllegalArgumentException("Unknown job: " + key);
        Object[] arguments = new Object[function.method().getParameterCount()];
		JsonObject defaults = function.definition().getAsJsonObject("defaults");
		JsonObject effectiveInput = null;
        int index = 0;
        for (Parameter parameter : function.method().getParameters()) {
            if (parameter.getType() == CancellationToken.class) { arguments[index++] = cancellation; continue; }
			if (parameter.getType() == SdkInvocationContext.class) {
				if (context == null) throw new IllegalStateException("SDK invocation context is only available in a connected worker");
				arguments[index++] = context;
				continue;
			}
			if (parameter.getType() == PlaceContextEvent.class) {
				if (effectiveInput == null) {
					effectiveInput = defaults.deepCopy();
					for (var entry : input.entrySet()) effectiveInput.add(entry.getKey(), entry.getValue().deepCopy());
				}
				arguments[index++] = new PlaceContextEvent<>(effectiveInput, gson,
					PlaceContextEvent.payloadType(parameter.getParameterizedType()));
				continue;
			}
            String name = parameterName(parameter);
            JsonElement value = input.has(name) ? input.get(name) : defaults.get(name);
            Input metadata = parameter.getAnnotation(Input.class);
            if (value == null && (metadata == null || metadata.required() || parameter.getType().isPrimitive()))
                throw new IllegalArgumentException("Missing input: " + name);
            arguments[index++] = gson.fromJson(value, parameter.getParameterizedType());
        }
        cancellation.throwIfCancellationRequested();
        try {
            Object result = function.method().invoke(function.target(), arguments);
            return result instanceof CompletionStage<?> future ? future.toCompletableFuture().get() : result;
        } catch (InvocationTargetException error) {
            if (error.getCause() instanceof Exception exception) throw exception;
            throw error;
        }
    }

    public JsonObject sync(boolean overwrite) throws Exception { return post("code/sync?overwrite=" + overwrite, manifest()); }

	private Config connectedConfig() {
		var active = config;
		if (active == null) throw new IllegalStateException("Call connect before contacting PlaceContext");
		return active;
	}

	private HttpRequest request(Config active, String path, JsonObject payload, Duration timeout) {
		return HttpRequest.newBuilder(URI.create(active.endpoint() + "/api/v1/projects/" + active.projectId() + "/" + path))
			.timeout(timeout).header("Authorization", "Bearer " + active.apiKey()).header("Content-Type", "application/json")
			.POST(HttpRequest.BodyPublishers.ofString(gson.toJson(payload))).build();
	}

	private JsonObject post(String path, JsonObject payload) throws IOException, InterruptedException {
		return post(connectedConfig(), path, payload);
	}

	private JsonObject post(Config active, String path, JsonObject payload) throws IOException, InterruptedException {
		var response = http.send(request(active, path, payload, Duration.ofSeconds(60)), HttpResponse.BodyHandlers.ofString());
		if (response.statusCode() < 200 || response.statusCode() >= 300) throw new RequestException(response.statusCode(), response.body());
		return JsonParser.parseString(response.body()).getAsJsonObject();
	}

	private CompletableFuture<SdkDataQueryResult> queryData(Config active, JsonObject lease, String name, JsonObject parameters) {
		var endpoint = URI.create(active.endpoint());
		var host = endpoint.getHost().toLowerCase(Locale.ROOT);
		if (!endpoint.getScheme().equals("https") && !host.equals("localhost") && !host.matches("127(?:\\.[0-9]{1,3}){3}")
			&& !host.equals("[::1]") && !host.equals("[0:0:0:0:0:0:0:1]"))
			throw new IllegalStateException("SDK data queries require HTTPS outside local loopback");
		var payload = lease.deepCopy();
		payload.addProperty("queryName", name);
		payload.add("parameters", parameters);
		return http.sendAsync(request(active, "sdk/data/query", payload, Duration.ofSeconds(15)), HttpResponse.BodyHandlers.ofString())
			.thenApply(response -> {
				if (response.statusCode() < 200 || response.statusCode() >= 300)
					throw new CompletionException(new SdkDataQueryException(response.statusCode()));
				return Objects.requireNonNull(gson.fromJson(response.body(), SdkDataQueryResult.class));
			});
	}

    private static final class RequestException extends IOException {
        final int status;
        RequestException(int status, String body) { super("PlaceContext request failed (" + status + "): " + body); this.status = status; }
    }

    public void serve(boolean once) throws Exception {
		var active = connectedConfig();
		post(active, "code/sync?overwrite=false", manifest());
        System.err.println("SDK '" + packageName + "' connected. Functions execute in this process.");
        while (!Thread.currentThread().isInterrupted()) {
            JsonObject claim = new JsonObject(); claim.addProperty("package", packageName);
            JsonElement received = post(active, "sdk/claim", claim).get("work");
            if (received == null || received.isJsonNull()) { Thread.sleep(1000); continue; }
            JsonObject work = received.getAsJsonObject();
            JsonObject lease = new JsonObject(); lease.add("id", work.get("id")); lease.add("lease", work.get("lease"));
            CancellationToken token = new CancellationToken();
			var context = new SdkInvocationContext((name, parameters) -> queryData(active, lease, name, parameters), token);
            Thread invocationThread = Thread.currentThread();
            AtomicReference<Exception> heartbeatError = new AtomicReference<>();
            Object heartbeatLock = new Object();
            boolean[] stopped = {false};
            ScheduledExecutorService heartbeat = Executors.newSingleThreadScheduledExecutor();
            heartbeat.scheduleWithFixedDelay(() -> {
                try { post(active, "sdk/heartbeat", lease); }
                catch (Exception error) {
                    synchronized (heartbeatLock) {
                        if (!stopped[0]) {
							heartbeatError.set(error); token.cancel(); context.complete(); invocationThread.interrupt();
						}
                    }
                }
            }, 2, 2, TimeUnit.SECONDS);
            JsonObject completed = lease.deepCopy();
            try {
                completed.add("output", gson.toJsonTree(invoke(work.get("function").getAsString(), work.getAsJsonObject("input"), token, context)));
            } catch (Exception error) {
                String message = error.toString(); completed.addProperty("error", message.substring(0, Math.min(message.length(), 4000)));
            } finally {
                synchronized (heartbeatLock) { stopped[0] = true; }
				context.complete();
                heartbeat.shutdownNow();
            }
            if (token.isCancellationRequested()) {
                Thread.interrupted();
                Exception error = heartbeatError.get();
                if (!(error instanceof RequestException request && request.status == 409)) throw error;
                System.err.println("SDK invocation cancelled: " + work.get("id"));
            } else {
                try { post(active, "sdk/complete", completed); }
                catch (RequestException error) { if (error.status != 409) throw error; }
                System.err.println("SDK completed " + work.get("function") + " (" + work.get("id") + ").");
            }
            if (once) return;
        }
    }

    public void run(String[] args) throws Exception {
        if (args.length > 0 && Set.of("invoke-path", "cancel", "status").contains(args[0])) {
            if (args.length != (args[0].equals("invoke-path") ? 4 : 3)) throw new IllegalArgumentException("Usage: invoke-path URL PROJECT_ID PATH | cancel URL PROJECT_ID | status URL PROJECT_ID; JSON on stdin");
            connect(args[1], UUID.fromString(args[2]), System.getenv("PLACECONTEXT_API_KEY"));
            JsonObject input = JsonParser.parseString(new String(System.in.readAllBytes(), StandardCharsets.UTF_8)).getAsJsonObject();
            JsonObject result = args[0].equals("invoke-path") ? invokePath(args[3], input) : args[0].equals("cancel") ? cancel(input) : getRun(input);
            System.out.println(gson.toJson(result)); return;
        }
        if (args.length == 1 && args[0].equals("manifest")) { System.out.println(gson.toJson(manifest())); return; }
        if (args.length == 2 && args[0].equals("invoke")) {
            JsonObject input = JsonParser.parseString(new String(System.in.readAllBytes(), StandardCharsets.UTF_8)).getAsJsonObject();
            System.out.println(gson.toJson(invoke(args[1], input, new CancellationToken()))); return;
        }
        if (args.length >= 3 && args.length <= 4 && Set.of("sync", "worker").contains(args[0])) {
            connect(args[1], UUID.fromString(args[2]), Objects.requireNonNull(System.getenv("PLACECONTEXT_API_KEY"), "Set PLACECONTEXT_API_KEY"));
            String flag = args[0].equals("sync") ? "--overwrite" : "--once";
            if (args.length == 4 && !args[3].equals(flag)) throw new IllegalArgumentException("Unknown flag: " + args[3]);
            if (args[0].equals("sync")) System.out.println(gson.toJson(sync(args.length == 4)));
            else serve(args.length == 4);
            return;
        }
        throw new IllegalArgumentException("Usage: manifest | sync URL PROJECT_ID [--overwrite] | worker URL PROJECT_ID [--once] | invoke FUNCTION");
    }
}
