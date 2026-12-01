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
    private String url;
    private UUID projectId;
    private String apiKey;

    public PlaceContextApp(String packageName) { this.packageName = Objects.requireNonNull(packageName); }

    public PlaceContextApp connect(String url, UUID projectId, String apiKey) {
        new Config(url, projectId, apiKey);
        this.url = url.replaceAll("/+$", "");
        this.projectId = Objects.requireNonNull(projectId);
        this.apiKey = Objects.requireNonNull(apiKey);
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
            int count = (job != null ? 1 : 0) + (human != null ? 1 : 0)
                + (agent != null ? 1 : 0) + (task != null ? 1 : 0);
            if (count == 0) {
                if (method.getAnnotationsByType(Step.class).length != 0) throw new IllegalArgumentException("Steps require a job, human or agent declaration");
                continue;
            }
            if (count != 1 || (target == null && !Modifier.isStatic(method.getModifiers())) || method.isVarArgs())
                throw new IllegalArgumentException("Methods need one declaration and an instance for non-static methods; varargs are unsupported");
            String key = job != null ? job.value() : human != null ? human.value() : agent != null ? agent.value()
                : task.value();
            for (Step step : method.getAnnotationsByType(Step.class)) {
                if (workflow == null) throw new IllegalArgumentException("Step methods require a @Workflow class");
                placements.add(new Placement(key, workflow.value(), step));
            }
            if (job != null) {
                JsonArray parameters = new JsonArray();
                JsonObject defaults = new JsonObject();
                for (Parameter parameter : method.getParameters()) {
                    if (parameter.getType() == CancellationToken.class) continue;
                    Input input = parameter.getAnnotation(Input.class);
                    String name = parameterName(parameter);
                    JsonObject field = new JsonObject();
                    field.addProperty("name", name);
                    field.addProperty("type", input != null && !input.type().isEmpty() ? input.type() : inputType(parameter.getType()));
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
            } else {
                add(task.value(), loop("agentTask", task.instructions(), task.responseField(), "automatic", task.connectionId(), task.model(), task.agentId(), task.agentKey()));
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
		return result;
    }

    public Object invoke(String key, JsonObject input, CancellationToken cancellation) throws Exception {
        Function function = jobs.get(key);
        if (function == null) throw new IllegalArgumentException("Unknown job: " + key);
        Object[] arguments = new Object[function.method().getParameterCount()];
        int index = 0;
        for (Parameter parameter : function.method().getParameters()) {
            if (parameter.getType() == CancellationToken.class) { arguments[index++] = cancellation; continue; }
            String name = parameterName(parameter);
            JsonElement value = input.has(name) ? input.get(name) : function.definition().getAsJsonObject("defaults").get(name);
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

    private JsonObject post(String path, JsonObject payload) throws IOException, InterruptedException {
        if (url == null) throw new IllegalStateException("Call connect before contacting PlaceContext");
        HttpRequest request = HttpRequest.newBuilder(URI.create(url + "/api/v1/projects/" + projectId + "/" + path))
            .timeout(Duration.ofSeconds(60)).header("Authorization", "Bearer " + apiKey).header("Content-Type", "application/json")
            .POST(HttpRequest.BodyPublishers.ofString(gson.toJson(payload))).build();
        HttpResponse<String> response = http.send(request, HttpResponse.BodyHandlers.ofString());
        if (response.statusCode() < 200 || response.statusCode() >= 300) throw new RequestException(response.statusCode(), response.body());
        return JsonParser.parseString(response.body()).getAsJsonObject();
    }

    private static final class RequestException extends IOException {
        final int status;
        RequestException(int status, String body) { super("PlaceContext request failed (" + status + "): " + body); this.status = status; }
    }

    public void serve(boolean once) throws Exception {
        sync(false);
        System.err.println("SDK '" + packageName + "' connected. Functions execute in this process.");
        while (!Thread.currentThread().isInterrupted()) {
            JsonObject claim = new JsonObject(); claim.addProperty("package", packageName);
            JsonElement received = post("sdk/claim", claim).get("work");
            if (received == null || received.isJsonNull()) { Thread.sleep(1000); continue; }
            JsonObject work = received.getAsJsonObject();
            JsonObject lease = new JsonObject(); lease.add("id", work.get("id")); lease.add("lease", work.get("lease"));
            CancellationToken token = new CancellationToken();
            Thread invocationThread = Thread.currentThread();
            AtomicReference<Exception> heartbeatError = new AtomicReference<>();
            Object heartbeatLock = new Object();
            boolean[] stopped = {false};
            ScheduledExecutorService heartbeat = Executors.newSingleThreadScheduledExecutor();
            heartbeat.scheduleWithFixedDelay(() -> {
                try { post("sdk/heartbeat", lease); }
                catch (Exception error) {
                    synchronized (heartbeatLock) {
                        if (!stopped[0]) { heartbeatError.set(error); token.cancel(); invocationThread.interrupt(); }
                    }
                }
            }, 2, 2, TimeUnit.SECONDS);
            JsonObject completed = lease.deepCopy();
            try {
                completed.add("output", gson.toJsonTree(invoke(work.get("function").getAsString(), work.getAsJsonObject("input"), token)));
            } catch (Exception error) {
                String message = error.toString(); completed.addProperty("error", message.substring(0, Math.min(message.length(), 4000)));
            } finally {
                synchronized (heartbeatLock) { stopped[0] = true; }
                heartbeat.shutdownNow();
            }
            if (token.isCancellationRequested()) {
                Thread.interrupted();
                Exception error = heartbeatError.get();
                if (!(error instanceof RequestException request && request.status == 409)) throw error;
                System.err.println("SDK invocation cancelled: " + work.get("id"));
            } else {
                try { post("sdk/complete", completed); }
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
