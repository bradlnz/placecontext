using System.Text.Json;
using System.Text.RegularExpressions;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.CodeSync;
public static class CodeManifestMapping
{
	private const int McpManifestVersion = 6;
	private const int SubWorkflowManifestVersion = 8;

	public readonly record struct WorkflowTarget(Guid Id, string Name);

    public static void Validate(CodeManifest manifest)
    {
		if (manifest is null || (manifest.Version is not (1 or 2 or 3 or 4) && manifest.Version != CodeQueueDefinition.ManifestVersion && manifest.Version != McpManifestVersion
			&& manifest.Version != CodeAgentDefinition.ManifestVersion && manifest.Version != SubWorkflowManifestVersion))
        {
			throw new ArgumentException("An unsupported code manifest version was supplied.");
        }

		if (manifest.Version == McpManifestVersion && !(manifest.Workflows?.Any(workflow => workflow?.Steps?.Any(step => step?.Mcp is not null) == true) ?? false))
			throw new ArgumentException("Version 6 requires a step MCP restriction.");
        ValidateKey(manifest.Package);
        if (manifest.Jobs is null || manifest.Workflows is null || manifest.Jobs.Count > 200 || manifest.Workflows.Count > 100)
        {
            throw new ArgumentException("A manifest supports up to 200 jobs and 100 workflows.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var job in manifest.Jobs)
        {
            if (job is null)
            {
                throw new ArgumentException("Job definitions cannot be null.");
            }

            ValidateKey(job.Key);
            ValidateName(job.Name);
            if (!keys.Add(job.Key))
            {
                throw new ArgumentException($"Duplicate job key '{job.Key}'.");
            }

            if (job.Parameters is null || job.Parameters.Count > 64 || job.Parameters.Any(parameter => parameter is null) || job.Parameters.Select(parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count() != job.Parameters.Count || job.Defaults.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"Job '{job.Key}' needs unique input parameters and an object of defaults.");
            }
        }

		var agents = ValidateAgents(manifest);
		var workflows = new Dictionary<string, WorkflowTarget>(StringComparer.Ordinal);
        var ids = keys.ToDictionary(key => key, _ => Guid.NewGuid(), StringComparer.Ordinal);
        foreach (var workflow in manifest.Workflows)
        {
            if (workflow is null)
            {
                throw new ArgumentException("Workflow definitions cannot be null.");
            }

            ValidateKey(workflow.Key);
            ValidateName(workflow.Name);
            if (!workflows.TryAdd(workflow.Key, new(Guid.NewGuid(), workflow.Name)) || workflow.Steps is null || workflow.Steps.Count is < 1 or > 200)
            {
                throw new ArgumentException("Workflow keys must be unique and each workflow needs 1–200 steps.");
            }
		}

		var hasSubWorkflows = manifest.Workflows.Any(workflow => workflow.Steps.Any(step => step?.Type == SubWorkflowChainAction.ActionType || step?.ChildWorkflow is not null));
		if (hasSubWorkflows != (manifest.Version == SubWorkflowManifestVersion))
			throw new ArgumentException("Sub-workflow steps require manifest version 8, and version 8 requires a sub-workflow step.");

		var interactiveWorkflows = new HashSet<string>(StringComparer.Ordinal);
		foreach (var workflow in manifest.Workflows)
		{
			if (manifest.Version < 4 && workflow.Steps.Any(step => step is { ResponseTimeoutSeconds: not null } or { OnTimeoutStep: not null }))
				throw new ArgumentException("Response timeouts require a version 4 code manifest.");
			if (manifest.Version < 3 && workflow.Steps.Any(step => step?.DelaySeconds is not null))
				throw new ArgumentException("Step delays require a version 3 code manifest.");

			if (manifest.Version < McpManifestVersion && workflow.Steps.Any(step => step?.Mcp is not null))
				throw new ArgumentException("Step MCP restrictions require manifest version 6 or later.");
			foreach (var step in workflow.Steps)
			{
				if (step is { AgentKey: { } agency, Mcp: { } binding }
					&& manifest.Agents?.FirstOrDefault(agent => agent.Key == agency)?.McpConnectionIds?.Contains(binding.ConnectionId) != true)
					throw new ArgumentException("The MCP connection must be assigned to the code-defined agent selected by this step.");
			}
            var stages = workflow.Steps.Select(step => ToStage(step, ids, agents, workflows)).ToArray();
			if (hasSubWorkflows && stages.Any(SubWorkflowValidation.RequiresInteractiveExecution))
				interactiveWorkflows.Add(workflow.Key);
            if (!stages.Any(stage => stage.Routing is not null))
                continue;
            if (manifest.Version == 1)
                throw new ArgumentException("Named workflow routing requires a version 2 code manifest.");
            if (stages.Any(stage => stage.Routing?.Key is null))
                throw new ArgumentException("Every step in a named workflow needs a key.");
            ChainStageRouting.Validate(stages);
            ValidateReachability(stages);
        }

		if (hasSubWorkflows)
		{
			_ = OrderWorkflows(manifest);
			if (manifest.Workflows.SelectMany(ChildKeys).Any(key => key is not null && interactiveWorkflows.Contains(key)))
				throw new ArgumentException("Sub-workflows must run automatically. Put waits and requests for human or external agent input in the parent workflow.");
		}
		ValidateQueues(manifest, workflows.Keys.ToHashSet(StringComparer.Ordinal));
	}

	/// <summary>Return a stable child-first order, rejecting missing children, cycles, and excessive depth.</summary>
	public static IReadOnlyList<CodeWorkflowDefinition> OrderWorkflows(CodeManifest manifest)
	{
		if (manifest.Version < SubWorkflowManifestVersion)
			return manifest.Workflows;

		var workflows = manifest.Workflows.ToDictionary(workflow => workflow.Key, StringComparer.Ordinal);
		var ordered = new List<CodeWorkflowDefinition>(workflows.Count);
		var heights = new Dictionary<string, int>(StringComparer.Ordinal);
		var visiting = new HashSet<string>(StringComparer.Ordinal);

		int Visit(CodeWorkflowDefinition workflow)
		{
			if (heights.TryGetValue(workflow.Key, out var existing))
				return existing;
			if (!visiting.Add(workflow.Key) || visiting.Count > SubWorkflowValidation.MaximumDepth)
				throw new ArgumentException("Sub-workflows cannot form a cycle or nest more than eight levels.");

			var height = 1;
			foreach (var key in ChildKeys(workflow))
			{
				if (key is null || !workflows.TryGetValue(key, out var child))
					throw new ArgumentException($"Sub-workflow '{key}' must be declared in the same manifest.");
				height = Math.Max(height, 1 + Visit(child));
			}
			if (height > SubWorkflowValidation.MaximumDepth)
				throw new ArgumentException("Sub-workflows cannot form a cycle or nest more than eight levels.");

			visiting.Remove(workflow.Key);
			heights.Add(workflow.Key, height);
			ordered.Add(workflow);
			return height;
		}

		foreach (var workflow in manifest.Workflows)
			Visit(workflow);
		return ordered;
	}

	private static IEnumerable<string?> ChildKeys(CodeWorkflowDefinition workflow)
		=> workflow.Steps.Where(step => step.Type == SubWorkflowChainAction.ActionType).Select(step => step.ChildWorkflow);

	private static void ValidateQueues(CodeManifest manifest, IReadOnlySet<string> workflows)
	{
		if (manifest.Queues is not { Count: > 0 } queues)
		{
			return;
		}

		if (manifest.Version < CodeQueueDefinition.ManifestVersion || queues.Count > 100)
		{
			throw new ArgumentException("Queue definitions require manifest version 5 and support up to 100 queues.");
		}

		var keys = new HashSet<string>(StringComparer.Ordinal);
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var queue in queues)
		{
			if (queue is null)
			{
				throw new ArgumentException("Queue definitions cannot be null.");
			}

			ValidateKey(queue.Key);
			if (!workflows.Contains(queue.Workflow) || !keys.Add(queue.Key))
			{
				throw new ArgumentException("Queue keys must be unique and each queue must target a workflow declared in the same manifest.");
			}

			var name = ChainQueueDefinition.ValidateSettings(queue.Name, queue.MessageTtlSeconds, queue.ReceiptRetentionDays,
				queue.MaxAttempts, queue.RetryDelaySeconds, queue.DeliveryDelaySeconds);
			if (!names.Add(name))
			{
				throw new ArgumentException("Queue names must be unique within the manifest.");
			}
		}
    }

	private static IReadOnlyDictionary<string, Guid> ValidateAgents(CodeManifest manifest)
	{
		var definitions = manifest.Agents ?? [];
		if ((manifest.Version < CodeAgentDefinition.ManifestVersion && definitions.Count > 0)
			|| (manifest.Version == CodeAgentDefinition.ManifestVersion && definitions.Count == 0) || definitions.Count > 32)
			throw new ArgumentException("Agent declarations require manifest version 7 or later and support up to 32 agents; version 7 requires an agent declaration.");
		var workflowKeys = manifest.Workflows.Where(workflow => workflow is not null).Select(workflow => workflow.Key).ToHashSet(StringComparer.Ordinal);
		var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
		foreach (var agent in definitions)
		{
			if (agent is null) throw new ArgumentException("Agent definitions cannot be null.");
			ValidateKey(agent.Key);
			if (!ids.TryAdd(agent.Key, Guid.NewGuid()))
				throw new ArgumentException($"Duplicate agent key '{agent.Key}'.");
			if (agent.ModelConnectionId == Guid.Empty || (agent.ModelConnectionId is null && agent.Model is not null)
				|| (agent.ModelConnectionId is not null && string.IsNullOrWhiteSpace(agent.Model)))
				throw new ArgumentException("Specify both an existing model connection and model, or neither.");
			var links = agent.WorkflowKeys ?? [];
			if (links.Any(key => !workflowKeys.Contains(key)) || links.Distinct(StringComparer.Ordinal).Count() != links.Count
				|| (links.Count > 0 && agent.WorkflowAccess == "none"))
				throw new ArgumentException("Assign unique workflows declared in the same package with explicit workflow access.");
		}
		var catalog = new PlaceContext.Application.Build.ProjectAgentCatalog
		{
			Agents = definitions.Select(agent => agent.ToProfile(ids[agent.Key],
				agent.ParentKey is null ? null : ids.TryGetValue(agent.ParentKey, out var parent) ? parent
				: throw new ArgumentException($"Unknown parent agent key '{agent.ParentKey}'."),
				(agent.WorkflowKeys ?? []).Select(_ => Guid.NewGuid()))).ToList()
		};
		catalog.Validate();
		return ids;
	}

    private static void ValidateReachability(IReadOnlyList<ChainStage> stages)
    {
        // Validated forward-only destinations let us visit each stage once in manifest order.
        var reachable = new HashSet<string>(StringComparer.Ordinal) { stages[0].Routing!.Key! };
        foreach (var stage in stages)
        {
            var route = stage.Routing!;
            if (!reachable.Contains(route.Key!))
                throw new ArgumentException($"Workflow step '{route.Key}' is unreachable from the first step.");
            if (route.NextStep is { } next && next != ChainStageRouting.End) reachable.Add(next);
            if (route.ElseStep is { } otherwise && otherwise != ChainStageRouting.End) reachable.Add(otherwise);
			if (stage.Action is LoopChainAction { OnTimeoutStep: { } timeout }) reachable.Add(timeout);
        }
    }

    private static void ValidateKey(string key)
    {
        if (key is null || key.Length > 120 || !Regex.IsMatch(key, @"\A[a-zA-Z][a-zA-Z0-9_.-]*\z"))
        {
            throw new ArgumentException("Code keys must start with a letter and contain letters, digits, dots, underscores or hyphens (up to 120 characters).");
        }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
        {
            throw new ArgumentException("Names are required and may contain up to 200 characters.");
        }
    }

    public static JobRequest ToJobRequest(CodeManifest manifest, CodeJobDefinition job) => new(Name: job.Name, Description: job.Description, MapImage: null, MapRuntimeId: null, MapSource: null, MapEntrypoint: null, MapFiles: null, InputPayloads: [job.Defaults.GetRawText()], MapEnv: new Dictionary<string, string>(), SdkPackage: manifest.Package, SdkFunction: job.Key, ReduceImage: null, ReduceRuntimeId: null, ReduceSource: null, ReduceEntrypoint: null, ReduceFiles: null, ReduceEnv: null, RetryCount: job.RetryCount, RetryDelaySeconds: job.RetryDelaySeconds, Parameters: job.Parameters.Select(parameter => new JobParameterRequest(parameter.Name, parameter.Label, parameter.Required, parameter.Type, parameter.Options)).ToArray());
    public static ChainStage ToStage(CodeWorkflowStep step, IReadOnlyDictionary<string, Guid> jobs, IReadOnlyDictionary<string, Guid>? agents = null,
		IReadOnlyDictionary<string, WorkflowTarget>? workflows = null)
    {
        if (step is null)
        {
            throw new ArgumentException("Workflow steps cannot be null.");
        }

		ChainGate? gate = step.When is null ? null : new ConditionGate(step.When);
		if (step.DelaySeconds is { } delay)
		{
			if (delay <= 0 || string.IsNullOrWhiteSpace(step.Key) || gate is not null)
				throw new ArgumentException("A positive step delay requires a named step without a when condition.");
			gate = new WaitGate(TimeSpan.FromSeconds(delay));
		}
        // In named workflows an omitted route ends that path; declaration order is never
        // an implicit destination. Legacy workflows still use the original linear progression.
        var routing = step.Key is null && step.NextStep is null && step.ElseStep is null
            ? null : new ChainStageRouting(step.Key, step.NextStep ?? ChainStageRouting.End,
                step.ElseStep ?? (step.When is null ? null : ChainStageRouting.End));
        if (routing is not null && step.When is { } when && !ConditionGate.IsValidRoutingExpression(when))
            throw new ArgumentException("Named workflow routes require a valid when condition.");
		if ((step.ResponseTimeoutSeconds is not null || step.OnTimeoutStep is not null)
			&& (string.IsNullOrWhiteSpace(step.Key)
				|| !(step.Type == LoopChainAction.HumanType || (step.Type == LoopChainAction.AgentType && step.AgentProvider == LoopChainAction.ExternalAgent))))
			throw new ArgumentException("A response timeout requires a named human or external agent step.");
		if (step.Mcp is not null && (step.Type != LoopChainAction.TaskType || routing is null))
			throw new ArgumentException("Step MCP restrictions require a named agent task.");
		var agentId = step.AgentId;
		if (step.AgentKey is { } key)
		{
			if (agentId is not null || step.Type is not (LoopChainAction.TaskType or LoopChainAction.AgentType)
				|| step.AgentProvider != LoopChainAction.AutomaticAgent || agents?.TryGetValue(key, out var declaredId) != true)
				throw new ArgumentException("AgentKey requires an automatic agent step, a code-defined agent in the same package, and no AgentId.");
			agentId = declaredId;
		}
		if (step.Type == SubWorkflowChainAction.ActionType)
		{
			if (string.IsNullOrWhiteSpace(step.Key))
				throw new ArgumentException("A sub-workflow requires a named step.");
			if (step.Job is not null || step.Instructions is not null || step.ResponseField is not null
				|| step.AgentId is not null || step.ConnectionId is not null || step.Model is not null)
				throw new ArgumentException("Sub-workflow steps cannot declare a job or agent input.");
			if (step.ChildWorkflow is null || workflows?.TryGetValue(step.ChildWorkflow, out var child) != true)
				throw new ArgumentException($"Sub-workflow '{step.ChildWorkflow}' must be declared in the same manifest.");
			return new ChainStage([], gate, action: new SubWorkflowChainAction(child.Id, child.Name), routing: routing);
		}
		if (step.ChildWorkflow is not null)
			throw new ArgumentException("ChildWorkflow can only be specified on a sub-workflow step.");

        if (step.Type == "job")
        {
            if (step.Job is null || !jobs.TryGetValue(step.Job, out var id))
            {
                throw new ArgumentException($"Unknown job key '{step.Job}'.");
            }

            return new ChainStage([id], gate, routing: routing);
        }

        if (step.Type is not (LoopChainAction.HumanType or LoopChainAction.AgentType or LoopChainAction.TaskType))
        {
            throw new ArgumentException($"Unknown SDK step type '{step.Type}'.");
        }

        return new ChainStage([], gate, action: new LoopChainAction(step.Type, step.Instructions!, step.ResponseField!, step.ResponseType, step.Type == LoopChainAction.HumanType ? LoopChainAction.ExternalAgent : step.AgentProvider, step.ConnectionId, step.Model, agentId, step.ResponseTimeoutSeconds, step.OnTimeoutStep, mcp: step.Mcp), routing: routing);
    }
}
