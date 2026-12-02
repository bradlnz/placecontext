using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PlaceContext.Sdk;

public sealed class PlaceContextApp
{
    private readonly string package;
    private SdkConfig? _config;
    private readonly List<Placement> _placements = [];
    private sealed record Placement(string Key, string Workflow, StepAttribute Step);

    public PlaceContextApp(string package, SdkConfig? config = null)
    {
        this.package = package;
        if (config is not null) { Configure(config); }
    }

    public PlaceContextApp Configure(SdkConfig config)
    {
        config.Validate();
        _config = config;
        return this;
    }

    private Task<JsonNode> RequestAsync(string path, JsonNode payload, CancellationToken ct = default)
    {
        var config = _config ?? throw new InvalidOperationException("Configure the SDK endpoint, project ID and API key first.");
        return PostAsync(config.Endpoint, config.ProjectId, config.ApiKey, path, payload, ct);
    }

    public Task<JsonNode> SyncAsync(bool overwrite = false, CancellationToken ct = default)
        => RequestAsync($"code/sync?overwrite={overwrite.ToString().ToLowerInvariant()}", Manifest(), ct);

    public Task<JsonNode> InvokePathAsync(string path, object input, CancellationToken ct = default)
        => RequestAsync("code/invoke", new JsonObject { ["package"] = package, ["path"] = path,
            ["input"] = JsonSerializer.SerializeToNode(input, Json) }, ct);

    public Task<JsonNode> CancelAsync(JsonNode run, CancellationToken ct = default)
        => RequestAsync("code/cancel", run.DeepClone(), ct);

    public Task<JsonNode> GetRunAsync(JsonNode run, CancellationToken ct = default)
        => RequestAsync("code/status", run.DeepClone(), ct);

    private readonly Dictionary<string, (MethodInfo Method, object? Target, JsonObject Definition)> _jobs = [];
    private readonly Dictionary<string, WorkflowAttribute> _workflows = [];
	private readonly List<(string Workflow, QueueAttribute Queue)> _queues = [];
	private readonly Dictionary<string, (AgentAttribute Agent, string? Parent, string[] Children)> _agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject?> _steps = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public PlaceContextApp Register<T>(T? target = default)
    {
		var type = typeof(T);
		var profile = type.GetCustomAttribute<AgentAttribute>();
		var parent = type.GetCustomAttribute<ParentAgentAttribute>();
		var children = type.GetCustomAttributes<ChildAgentAttribute>().Select(child => child.Key).ToArray();
		if (profile is not null)
			_agents.Add(profile.Key, (profile, parent?.Key, children));
		else if (parent is not null || children.Length != 0)
			throw new ArgumentException("[ParentAgent] and [ChildAgent] require an [Agent] class.");

        var workflow = type.GetCustomAttribute<WorkflowAttribute>();
		var queues = type.GetCustomAttributes<QueueAttribute>().ToArray();
		if (queues.Length != 0 && workflow is null)
			throw new ArgumentException("[Queue] requires a [Workflow] class.");
        if (workflow is not null)
        {
            _steps.Add(workflow.Key, null);
            _workflows.Add(workflow.Key, workflow);
			_queues.AddRange(queues.Select(queue => (workflow.Key, queue)));
        }
        foreach (var method in typeof(T).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
        {
            var declarations = method.GetCustomAttributes().Where(a => a is JobAttribute
                or HumanInTheLoopAttribute or AgentInTheLoopAttribute or AgentTaskAttribute or SubWorkflowAttribute).ToArray();
			var routing = method.GetCustomAttributes<StepAttribute>().ToArray();
            if (declarations.Length == 0)
            {
                if (routing.Length != 0) { throw new ArgumentException("Steps require a job, human, agent or sub-workflow declaration."); }
                continue;
            }
            if (declarations.Length != 1 || method.ContainsGenericParameters || (!method.IsStatic && target is null))
            {
                throw new ArgumentException($"{method.Name} needs one declaration and a target for instance methods; generic methods are unsupported.");
            }
            var key = declarations[0] switch
            {
                JobAttribute value => value.Key,
                HumanInTheLoopAttribute value => value.Key,
                AgentInTheLoopAttribute value => value.Key,
                AgentTaskAttribute value => value.Key,
				SubWorkflowAttribute value => value.Key,
                _ => throw new ArgumentException("Unknown declaration.")
            };
            foreach (var placement in routing)
            {
                if (workflow is null) { throw new ArgumentException("Step methods require a [Workflow] class."); }
                _placements.Add(new(key, workflow.Key, placement));
            }
            switch (declarations[0])
            {
                case JobAttribute job:
                    var parameters = new JsonArray();
                    var defaults = new JsonObject();
                    foreach (var p in method.GetParameters())
                    {
                        if (p.ParameterType == typeof(CancellationToken) || p.ParameterType == typeof(SdkInvocationContext) || IsPlaceContextEvent(p.ParameterType)) { continue; }
                        if (p.ParameterType.IsByRef || p.GetCustomAttribute<ParamArrayAttribute>() is not null)
                        {
                            throw new ArgumentException("Jobs require named value parameters.");
                        }
                        parameters.Add(new JsonObject { ["name"] = p.Name, ["type"] = InputType(p.ParameterType), ["required"] = !p.HasDefaultValue });
                        if (p.HasDefaultValue)
                        {
                            defaults[p.Name!] = JsonSerializer.SerializeToNode(p.DefaultValue, Json);
                        }
                    }
                    _steps.Add(job.Key, new JsonObject { ["type"] = "job", ["job"] = job.Key });
                    _jobs.Add(job.Key, (method, target, new JsonObject { ["key"] = job.Key, ["name"] = job.Name ?? job.Key,
                        ["description"] = job.Description, ["parameters"] = parameters, ["defaults"] = defaults }));
                    break;
                case HumanInTheLoopAttribute human:
                    _steps.Add(human.Key, new JsonObject { ["type"] = "humanInput", ["instructions"] = human.Instructions,
                        ["responseField"] = human.ResponseField, ["responseType"] = human.ResponseType, ["agentProvider"] = "external" });
                    break;
                case AgentInTheLoopAttribute agent:
                    _steps.Add(agent.Key, new JsonObject { ["type"] = "agentInput", ["instructions"] = agent.Instructions,
                        ["responseField"] = agent.ResponseField, ["agentProvider"] = agent.Provider, ["connectionId"] = agent.ConnectionId,
                        ["model"] = agent.Model, ["agentId"] = agent.AgentId });
					if (agent.AgentKey is not null) _steps[agent.Key]!["agentKey"] = agent.AgentKey;
                    break;
				case SubWorkflowAttribute nested:
					if (routing.Length == 0 || routing.Any(step => step.Key is null))
						throw new ArgumentException("A sub-workflow requires a named step.");
					_steps.Add(nested.Key, new JsonObject { ["type"] = "subWorkflow", ["childWorkflow"] = nested.ChildWorkflow });
					break;
                case AgentTaskAttribute task:
                    _steps.Add(task.Key, new JsonObject { ["type"] = "agentTask", ["instructions"] = task.Instructions,
                        ["responseField"] = task.ResponseField, ["agentProvider"] = "automatic", ["connectionId"] = task.ConnectionId,
                        ["model"] = task.Model, ["agentId"] = task.AgentId });
					if (task.AgentKey is not null) _steps[task.Key]!["agentKey"] = task.AgentKey;
					if (TaskMcp(task) is { } mcp)
					{
						if (!_placements.Any(placement => placement.Key == task.Key))
							throw new ArgumentException("MCP restrictions require a named agent task step.");
						_steps[task.Key]!["mcp"] = mcp;
					}
                    break;
            }
        }
        return this;
    }

	private static JsonObject? TaskMcp(AgentTaskAttribute task)
	{
		if (task.McpConnectionId is null && task.McpTools is null)
			return null;
		if (!TryConfiguredGuid(task.McpConnectionId, out var connectionId))
			throw new ArgumentException("Choose an existing MCP connection for the agent task.");
		if (task.McpTools is not { Length: >= 1 and <= 32 } tools
			|| tools.Any(tool => tool is null || tool.Length is < 1 or > 200
				|| tool.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')))
			|| tools.Distinct(StringComparer.Ordinal).Count() != tools.Length)
			throw new ArgumentException("Provide 1–32 distinct literal MCP tool names.");
		if (task.AgentKey is null
			? !TryConfiguredGuid(task.AgentId, out _)
			: string.IsNullOrWhiteSpace(task.AgentKey) || task.AgentId is not null)
			throw new ArgumentException("MCP restrictions need exactly one configured AgentId or AgentKey.");
		if (!TryConfiguredGuid(task.ConnectionId, out _) || string.IsNullOrWhiteSpace(task.Model))
			throw new ArgumentException("An automatic agent task requires a configured model connection and model.");
		return new JsonObject { ["connectionId"] = connectionId.ToString(), ["tools"] = JsonSerializer.SerializeToNode(tools, Json) };
	}

	private static bool TryConfiguredGuid(string? value, out Guid id)
		=> Guid.TryParseExact(value, "D", out id) && id != Guid.Empty
			&& string.Equals(value, id.ToString(), StringComparison.OrdinalIgnoreCase);

    private static string InputType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return "text";
        }
        if (type == typeof(bool))
        {
            return "checkbox";
        }
        if (type == typeof(Guid))
        {
            return "uuid";
        }
        if (type == typeof(DateOnly))
        {
            return "date";
        }
        if (type == typeof(int) || type == typeof(long) || type == typeof(short))
        {
            return "integer";
        }
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
        {
            return "number";
        }
        return "json";
    }

    private static IEnumerable<string> Successors(StepAttribute step)
        => new[] { step.NextStep, step.ElseStep, step.OnTimeoutStep }.OfType<string>().Where(k => k != "$end").Distinct(StringComparer.Ordinal);

    private static Placement[] OrderNamedSteps(Placement[] steps)
    {
        var byKey = new Dictionary<string, Placement>(StringComparer.Ordinal);
        foreach (var placement in steps)
        {
            var step = placement.Step;
            if (step.Key is null || !Regex.IsMatch(step.Key, @"\A[A-Za-z][A-Za-z0-9_.-]{0,119}\z")
                || !byKey.TryAdd(step.Key, placement))
            {
                throw new ArgumentException("Named workflows require every step to have a unique key and no numeric order.");
            }
            if (step.ElseStep is not null && string.IsNullOrWhiteSpace(step.When))
            {
                throw new ArgumentException("ElseStep requires When.");
            }
        }
        var incoming = byKey.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        foreach (var placement in steps)
        {
            foreach (var target in Successors(placement.Step))
            {
                if (!incoming.TryGetValue(target, out var count))
                {
                    throw new ArgumentException($"Unknown next step: {target}");
                }
                incoming[target] = count + 1;
            }
        }
        var ready = new SortedSet<string>(incoming.Where(e => e.Value == 0).Select(e => e.Key), StringComparer.Ordinal);
        if (ready.Count != 1)
        {
            throw new ArgumentException("Named workflows require one starting step.");
        }
        var ordered = new List<Placement>(steps.Length);
        while (ready.Count != 0)
        {
            var key = ready.Min!;
            ready.Remove(key);
            var placement = byKey[key];
            ordered.Add(placement);
            foreach (var target in Successors(placement.Step))
            {
                if (--incoming[target] == 0)
                {
                    ready.Add(target);
                }
            }
        }
        if (ordered.Count != steps.Length)
        {
            throw new ArgumentException("Named workflows cannot contain cycles.");
        }
        return ordered.ToArray();
    }

    public JsonObject Manifest()
    {
        if (_placements.Any(p => !_workflows.ContainsKey(p.Workflow)))
        {
            throw new ArgumentException("A step references an undeclared workflow.");
        }
        var workflows = new JsonArray();
		var hasMcp = false;
		var hasNested = false;
        foreach (var (key, attribute) in _workflows)
        {
            var steps = _placements.Where(p => p.Workflow == key).ToArray();
            if (steps.Any(p => p.Step.Key is not null))
            {
                steps = OrderNamedSteps(steps);
            }
            else
            {
                if (steps.Length == 0 || steps.Any(p => p.Step.Order < 1)
                    || steps.Select(p => p.Step.Order).Distinct().Count() != steps.Length)
                {
                    throw new ArgumentException($"Workflow '{key}' requires steps with unique positive orders.");
                }
                if (steps.Any(p => p.Step.NextStep is not null || p.Step.ElseStep is not null))
                {
                    throw new ArgumentException("Routing requires a named step.");
                }
                steps = steps.OrderBy(p => p.Step.Order).ToArray();
            }
            var definitions = new JsonArray();
            foreach (var (stepKey, _, step) in steps)
            {
                var definition = _steps[stepKey]!.DeepClone().AsObject();
                definition["when"] = step.When;
				if (definition["type"]!.GetValue<string>() == "subWorkflow")
				{
					var child = definition["childWorkflow"]?.GetValue<string>();
					if (string.IsNullOrWhiteSpace(child) || child == key || !_workflows.ContainsKey(child))
						throw new ArgumentException("A sub-workflow must target a different workflow declared in the same package.");
					hasNested = true;
				}
				if (definition["agentKey"] is { } agentKey && (!_agents.ContainsKey(agentKey.GetValue<string>())
					|| definition["agentId"] is not null || definition["agentProvider"]?.GetValue<string>() != "automatic"))
					throw new ArgumentException("AgentKey requires an automatic agent step and a profile declared in the same SDK package. Do not also set AgentId.");
				if (definition["mcp"] is { } mcp)
				{
					if (step.Key is null)
						throw new ArgumentException("MCP restrictions require a named agent task step.");
					if (definition["agentKey"] is { } selectedKey)
					{
						var connectionId = Guid.Parse(mcp["connectionId"]!.GetValue<string>());
						var assigned = _agents[selectedKey.GetValue<string>()].Agent.McpConnectionIds ?? [];
						if (!assigned.Any(id => TryConfiguredGuid(id, out var configured) && configured == connectionId))
							throw new ArgumentException("The MCP connection must already be assigned to the code-defined agent selected by this step.");
					}
					hasMcp = true;
				}
				if (step.DelaySeconds != 0)
				{
					if (step.DelaySeconds < 0 || step.Key is null || step.When is not null)
						throw new ArgumentException("A positive DelaySeconds requires a named step without When.");
					definition["delaySeconds"] = step.DelaySeconds;
				}
				if (step.ResponseTimeoutSeconds != 0 || step.OnTimeoutStep is not null)
				{
					if (step.ResponseTimeoutSeconds <= 0 || step.Key is null || step.OnTimeoutStep is "" or "$end"
						|| !(definition["type"]?.GetValue<string>() == "humanInput"
							|| (definition["type"]?.GetValue<string>() == "agentInput" && definition["agentProvider"]?.GetValue<string>() == "external")))
						throw new ArgumentException("A positive response timeout and optional named timeout route require a named human or external agent step.");
					definition["responseTimeoutSeconds"] = step.ResponseTimeoutSeconds;
					if (step.OnTimeoutStep is not null) definition["onTimeoutStep"] = step.OnTimeoutStep;
				}
                if (step.Key is not null)
                {
                    definition["key"] = step.Key;
                    definition["nextStep"] = step.NextStep ?? "$end";
                    if (!string.IsNullOrWhiteSpace(step.When))
                    {
                        definition["elseStep"] = step.ElseStep ?? "$end";
                    }
                }
                definitions.Add(definition);
            }
            workflows.Add(new JsonObject { ["key"] = key, ["name"] = attribute.Name ?? key,
                ["description"] = attribute.Description, ["steps"] = definitions });
        }
		var version = hasNested ? 8
			: _agents.Count > 0 ? 7
			: hasMcp ? 6
			: _queues.Count > 0 ? 5
			: _placements.Any(p => p.Step.ResponseTimeoutSeconds != 0) ? 4
			: _placements.Any(p => p.Step.DelaySeconds != 0) ? 3
			: _placements.Any(p => p.Step.Key is not null) ? 2 : 1;
        var manifest = new JsonObject { ["version"] = version, ["package"] = package,
            ["jobs"] = new JsonArray(_jobs.Values.Select(j => j.Definition.DeepClone()).ToArray()), ["workflows"] = workflows };
		if (_queues.Count != 0) manifest["queues"] = QueueManifest();
		if (_agents.Count != 0) manifest["agents"] = AgentManifest();
		return manifest;
    }

	private JsonArray QueueManifest()
	{
		if (_queues.Count > 100)
			throw new ArgumentException("A manifest can declare up to 100 queues.");
		var keys = new HashSet<string>(StringComparer.Ordinal);
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var queues = new JsonArray();
		foreach (var (workflow, queue) in _queues)
		{
			if (!keys.Add(queue.Key))
				throw new ArgumentException($"Duplicate queue key '{queue.Key}'.");
			queues.Add(queue.Definition(workflow, names));
		}
		return queues;
	}

	private JsonArray AgentManifest()
	{
		var parents = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var (key, (_, parent, children)) in _agents)
		{
			if (parent is not null) Link(key, parent);
			foreach (var child in children) Link(child, key);
		}
		foreach (var key in parents.Keys)
		{
			var visited = new HashSet<string>(StringComparer.Ordinal) { key };
			for (var current = key; parents.TryGetValue(current, out var parent); current = parent)
			{
				if (!visited.Add(parent))
					throw new ArgumentException("Agent parent relationships cannot contain cycles.");
			}
		}
		return new JsonArray(_agents.Select(pair =>
		{
			var (key, (agent, _, _)) = pair;
			return JsonSerializer.SerializeToNode(new
			{
				key, name = agent.Name ?? key, agent.Instructions, parentKey = parents.GetValueOrDefault(key),
				agent.ModelConnectionId, agent.Model, agent.WorkflowAccess, agent.TableAccess, agent.SourceAccess,
				agent.ArtifactAccess, agent.WorkflowKeys, agent.McpConnectionIds, agent.SourceCapabilities
			}, Json);
		}).ToArray());

		void Link(string child, string parent)
		{
			if (!_agents.ContainsKey(child) || !_agents.ContainsKey(parent))
				throw new ArgumentException("Agent relationships must reference profiles declared in this SDK package.");
			if (!parents.TryAdd(child, parent) && parents[child] != parent)
				throw new ArgumentException($"Agent '{child}' has conflicting parents.");
		}
	}

    public async Task<JsonNode> SyncAsync(string url, Guid projectId, string apiKey, bool overwrite = false, CancellationToken ct = default)
    {
        Configure(new(url, projectId, apiKey));
        return await SyncAsync(overwrite, ct);
    }

    private static async Task<JsonNode> PostAsync(string url, Guid projectId, string apiKey, string path, JsonNode payload, CancellationToken ct)
    {
        var uri = new Uri(url);
        if (uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("Provide an HTTP(S) server URL without credentials, query, or fragment.");
        }
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{url.TrimEnd('/')}/api/v1/projects/{projectId}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(payload);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"PlaceContext request failed ({(int)response.StatusCode}): {body}", null, response.StatusCode);
        }
        return JsonNode.Parse(body)!;
    }

	private static bool IsPlaceContextEvent(Type type)
		=> type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PlaceContextEvent<>);

	private static JsonElement ApplyInputDefaults(JsonElement payload, JsonObject defaults)
	{
		if (defaults.Count == 0) return payload;
		var effective = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
		foreach (var entry in defaults)
			effective[entry.Key] = JsonSerializer.SerializeToElement(entry.Value, Json);
		foreach (var entry in payload.EnumerateObject())
			effective[entry.Name] = entry.Value;
		return JsonSerializer.SerializeToElement(effective, Json);
	}

    public Task<object?> InvokeAsync(string key, JsonElement payload, CancellationToken ct = default)
		=> InvokeCoreAsync(key, payload, null, ct);

	private async Task<object?> InvokeCoreAsync(string key, JsonElement payload, SdkInvocationContext? context, CancellationToken ct)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Job input must be a JSON object.");
        }
        var (method, target, definition) = _jobs[key];
		JsonElement? eventInput = null;
		object? Bind(ParameterInfo parameter)
		{
			if (parameter.ParameterType == typeof(CancellationToken)) return ct;
			if (IsPlaceContextEvent(parameter.ParameterType))
			{
				eventInput ??= ApplyInputDefaults(payload, definition["defaults"]!.AsObject());
				var dataType = parameter.ParameterType.GetGenericArguments()[0];
				var data = eventInput.Value.Deserialize(dataType, Json);
				return Activator.CreateInstance(parameter.ParameterType, [data]);
			}
			if (parameter.ParameterType == typeof(SdkInvocationContext))
			{
				return context ?? throw new InvalidOperationException("SDK invocation context is only available in a connected worker.");
			}
			return payload.TryGetProperty(parameter.Name!, out var value) ? value.Deserialize(parameter.ParameterType, Json)
				: parameter.HasDefaultValue ? parameter.DefaultValue
				: throw new ArgumentException($"Missing input: {parameter.Name}");
		}
		var arguments = method.GetParameters().Select(Bind).ToArray();
        var stdout = Console.Out;
        try
        {
            Console.SetOut(Console.Error);
            var result = method.Invoke(target, arguments);
			if (result is ValueTask pending)
			{
				await pending.ConfigureAwait(false);
				return null;
			}
			var returnType = method.ReturnType;
			var isGenericValueTask = returnType.IsGenericType
				&& returnType.GetGenericTypeDefinition() == typeof(ValueTask<>);
			if (isGenericValueTask)
				result = returnType.GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(result, null);
			if (result is Task task)
			{
				await task.ConfigureAwait(false);
				return task.GetType().GetProperty("Result")?.GetValue(task);
			}
			return result;
        }
        finally
        {
            Console.SetOut(stdout);
        }
    }

    public async Task RunAsync(string[] args)
    {
        if (args.FirstOrDefault() is "invoke-path" or "cancel" or "status")
        {
            if (args.Length != (args[0] == "invoke-path" ? 4 : 3))
            {
                throw new ArgumentException("Usage: invoke-path URL PROJECT_ID PATH | cancel URL PROJECT_ID | status URL PROJECT_ID; JSON on stdin.");
            }
            Configure(new(args[1], Guid.Parse(args[2]), Environment.GetEnvironmentVariable("PLACECONTEXT_API_KEY") ?? ""));
            var input = JsonNode.Parse(await Console.In.ReadToEndAsync())!;
            var response = args[0] == "invoke-path" ? await InvokePathAsync(args[3], input)
                : args[0] == "cancel" ? await CancelAsync(input) : await GetRunAsync(input);
            Console.WriteLine(response.ToJsonString());
            return;
        }
        if (args.FirstOrDefault() == "sync")
        {
            if (args.Length is not (3 or 4) || (args.Length == 4 && args[3] != "--overwrite"))
            {
                throw new ArgumentException("Usage: sync URL PROJECT_ID [--overwrite]; set PLACECONTEXT_API_KEY.");
            }
            var key = Environment.GetEnvironmentVariable("PLACECONTEXT_API_KEY")
                ?? throw new InvalidOperationException("Set PLACECONTEXT_API_KEY.");
            Console.WriteLine(await SyncAsync(args[1], Guid.Parse(args[2]), key, args.Length == 4));
            return;
        }
        if (args.SequenceEqual(new[] { "manifest" }))
        {
            Console.WriteLine(Manifest().ToJsonString());
            return;
        }
        if (args.FirstOrDefault() == "worker")
        {
            if (args.Length is not (3 or 4) || (args.Length == 4 && args[3] != "--once"))
            {
                throw new ArgumentException("Usage: worker URL PROJECT_ID [--once]; set PLACECONTEXT_API_KEY.");
            }
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            try
            {
                await ServeAsync(args[1], Guid.Parse(args[2]), Environment.GetEnvironmentVariable("PLACECONTEXT_API_KEY")
                    ?? throw new InvalidOperationException("Set PLACECONTEXT_API_KEY."), args.Length == 4, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            return;
        }
        if (args.Length == 2 && args[0] == "invoke")
        {
            var input = await Console.In.ReadToEndAsync();
            Console.WriteLine(JsonSerializer.Serialize(await InvokeAsync(args[1], JsonSerializer.Deserialize<JsonElement>(input)), Json));
            return;
        }
        throw new ArgumentException("Usage: manifest | sync URL PROJECT_ID [--overwrite] | worker URL PROJECT_ID [--once] | invoke FUNCTION");
    }

    public Task ServeAsync(bool once = false, CancellationToken ct = default)
    {
        var config = _config ?? throw new InvalidOperationException("Configure the SDK endpoint, project ID and API key first.");
        return ServeAsync(config.Endpoint, config.ProjectId, config.ApiKey, once, ct);
    }

    public async Task ServeAsync(string url, Guid projectId, string apiKey, bool once = false, CancellationToken ct = default)
    {
        await SyncAsync(url, projectId, apiKey, ct: ct);
        Console.Error.WriteLine($"SDK '{package}' connected. Functions execute in this process.");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var claim = await PostAsync(url, projectId, apiKey, "sdk/claim", new JsonObject { ["package"] = package }, ct);
            if (claim["work"] is not JsonObject work)
            {
                await Task.Delay(1000, ct);
                continue;
            }
            JsonObject Lease() => new() { ["id"] = work["id"]!.DeepClone(), ["lease"] = work["lease"]!.DeepClone() };
            using var invocationStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
			async Task<SdkDataQueryResult> QueryDataAsync(string name, IReadOnlyDictionary<string, object?>? parameters, CancellationToken token)
			{
				var origin = new Uri(url);
				if (origin.Scheme != Uri.UriSchemeHttps && !origin.IsLoopback)
				{
					throw new InvalidOperationException("SDK data queries require HTTPS outside local loopback.");
				}
				var request = Lease();
				request["queryName"] = name;
				request["parameters"] = JsonSerializer.SerializeToNode(parameters, Json);
				try
				{
					var reply = await PostAsync(url, projectId, apiKey, "sdk/data/query", request, token);
					return reply.Deserialize<SdkDataQueryResult>(Json) ?? throw new InvalidOperationException("Missing SDK data query result.");
				}
				catch (HttpRequestException error)
				{
					throw new HttpRequestException("The saved query was unavailable for this SDK invocation.", null, error.StatusCode);
				}
			}
			var context = new SdkInvocationContext(QueryDataAsync, invocationStop.Token);
            Exception? heartbeatError = null;
            using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            async Task HeartbeatAsync()
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(2000, heartbeatStop.Token);
                        await PostAsync(url, projectId, apiKey, "sdk/heartbeat", Lease(), heartbeatStop.Token);
                    }
                }
                catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
                catch (Exception error)
                {
                    heartbeatError = error;
                    await invocationStop.CancelAsync();
                }
            }
            var heartbeat = HeartbeatAsync();
            var completed = Lease();
            try
            {
                var result = await Task.Run(() => InvokeCoreAsync(work["function"]!.GetValue<string>(),
					work["input"]!.Deserialize<JsonElement>(), context, invocationStop.Token), ct);
                completed["output"] = JsonSerializer.SerializeToNode(result, Json);
            }
            catch (Exception ex)
            {
                var message = ex.GetBaseException().Message;
                completed["error"] = message[..Math.Min(message.Length, 4000)];
            }
            finally
            {
				context.Complete();
                await heartbeatStop.CancelAsync();
                try { await heartbeat; }
                catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
            }
            ct.ThrowIfCancellationRequested();
            if (heartbeatError is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Conflict })
            {
                Console.Error.WriteLine($"SDK invocation cancelled: {work["id"]}.");
            }
            else if (heartbeatError is not null) { throw heartbeatError; }
            else
            {
                try { await PostAsync(url, projectId, apiKey, "sdk/complete", completed, ct); }
                catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Conflict) { }
                Console.Error.WriteLine($"SDK finished {work["function"]} ({work["id"]}).");
            }
            if (once)
            {
                return;
            }
        }
    }
}
