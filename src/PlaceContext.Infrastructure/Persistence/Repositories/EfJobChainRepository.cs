using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Infrastructure.Persistence;

public sealed class EfJobChainRepository : IJobChainRepository
{
    private readonly AppDbContext _db;

    public EfJobChainRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(JobChain chain, CancellationToken ct = default)
        => await _db.JobChains.AddAsync(ToRow(chain), ct);

    public async Task UpdateAsync(JobChain chain, CancellationToken ct = default)
    {
        var existing = await _db.JobChains.FindAsync(new object[] { chain.Id }, ct);
        if (existing is null)
        {
            return;
        }
        // The domain aggregate retains the revision it was loaded with. Compare against
        // that revision rather than the freshly fetched row to prevent concurrent overwrites.
        _db.Entry(existing).Property(x => x.UpdatedAt).OriginalValue = chain.OriginalUpdatedAt;
        existing.Name = chain.Name;
        existing.Description = chain.Description;
        existing.StagesJson = SerializeStages(chain.Stages);
        existing.UpdatedAt = chain.UpdatedAt;
    }

    public async Task RemoveAsync(Guid chainId, CancellationToken ct = default)
    {
        var existing = await _db.JobChains.FindAsync(new object[] { chainId }, ct);
        if (existing is not null)
        {
            _db.JobChains.Remove(existing);
        }
    }

    public async Task<JobChain?> GetByIdAsync(Guid chainId, CancellationToken ct = default)
    {
        var row = await _db.JobChains.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chainId, ct);
        return row is null ? null : ToDomain(row);
    }

    public async Task<IReadOnlyList<JobChain>> ListForProjectAsync(Guid projectId, CancellationToken ct = default)
    {
        var rows = await _db.JobChains.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
        return rows.Select(ToDomain).ToList();
    }

    private static JobChainRow ToRow(JobChain c) => new()
    {
        Id = c.Id,
        ProjectId = c.ProjectId,
        Name = c.Name,
        Description = c.Description,
        StagesJson = SerializeStages(c.Stages),
        CreatedAt = c.CreatedAt,
        UpdatedAt = c.UpdatedAt,
    };

    private static readonly JsonSerializerOptions GateJsonOptions = new()
    {
        WriteIndented = false,
    };

    private static string SerializeStages(IReadOnlyList<ChainStage> stages)
        => JsonSerializer.Serialize(stages.Select(SerializeStage));

    /// <summary>Serializes a single stage: as a job-id array when there's no gate or else-branch
    /// (backward compatible), or as an object when gates/else-branch are present.</summary>
    private static object SerializeStage(ChainStage s)
    {
        if (s.Gate is null && s.ElseBranch is null && s.Action is null && s.ExecutionPolicy is null && s.Routing is null)
        {
            return s.JobIds; // plain array — legacy compat
        }
        var payload = new
        {
            jobs = s.JobIds,
            executionPolicy = s.ExecutionPolicy,
            action = SerializeAction(s.Action),
            gate = SerializeGate(s.Gate),
            elseBranch = s.ElseBranch?.Select(SerializeStage).ToList()
        };
        if (s.Routing is null)
            return payload; // Keep the legacy shape and stored code-sync fingerprint unchanged.

        // Older runners ignore unknown stage properties. Hide jobs/actions from them as well,
        // so they refuse the stage instead of executing mutually exclusive branches linearly.
		var version = s.Action is LoopChainAction { ResponseTimeoutSeconds: not null } ? 3 : 2;
        return new { namedSdkStage = payload, routingVersion = version, routing = s.Routing };
    }

    private static object? SerializeAction(ChainAction? action) => action switch
    {
        null => null,
        ParallelWorkflowsChainAction parallel => new { type = parallel.Type, branches = parallel.Branches, outputField = parallel.OutputField },
        SubWorkflowChainAction child => new { type = child.Type, workflowId = child.WorkflowId, workflowName = child.WorkflowName },
        ContainerBuildChainAction build => new { type = build.Type, build.Dockerfile, build.ContextField, build.OutputField, build.TimeoutSeconds, build.AllowNetwork },
        ContainerRunChainAction container => new { type = container.Type, container.Image, container.ImageField, container.OutputField, container.Command, container.Port, container.MemoryMb, container.Cpus, container.TimeoutSeconds, container.AllowNetwork },
        VirtualMachineChainAction vm => new
        {
            type = vm.Type,
            imageProfile = vm.ImageProfile,
            command = vm.Command,
            outputField = vm.OutputField,
            memoryMb = vm.MemoryMb,
            cpus = vm.Cpus,
            timeoutSeconds = vm.TimeoutSeconds,
            allowNetwork = vm.AllowNetwork,
            pauseForLogin = vm.PauseForLogin,
            loginProfileId = vm.LoginProfileId,
        },
        QueryDataChainAction query => new { type = query.Type, sql = query.Sql, outputField = query.OutputField },
        ScoringGateChainAction score => new { type = score.Type, inputField = score.InputField, outputField = score.OutputField, criteria = score.Criteria, passScore = score.PassScore, minimumConfidence = score.MinimumConfidence, stopOnFailure = score.StopOnFailure },
        RepeatFlowChainAction repeat => new { type = repeat.Type, untilCondition = repeat.UntilCondition, maxAttempts = repeat.MaxAttempts },
		LoopChainAction { ResponseTimeoutSeconds: not null } timed => new
		{
			type = timed.Type, instructions = timed.Instructions, responseField = timed.ResponseField,
			responseType = timed.ResponseType, agentProvider = timed.AgentProvider,
			responseTimeoutSeconds = timed.ResponseTimeoutSeconds, onTimeoutStep = timed.OnTimeoutStep,
		},
		LoopChainAction { Mcp: not null } scoped => new
		{
			type = AgentStepMcp.PersistedActionType, mcp = scoped.Mcp,
			instructions = scoped.Instructions, responseField = scoped.ResponseField,
			responseType = scoped.ResponseType, agentProvider = scoped.AgentProvider,
			connectionId = scoped.ConnectionId, model = scoped.Model, agentId = scoped.AgentId,
		},
        LoopChainAction loop => new
        {
            type = loop.Type,
            instructions = loop.Instructions,
            responseField = loop.ResponseField,
            responseType = loop.ResponseType,
            agentProvider = loop.AgentProvider,
            connectionId = loop.ConnectionId, model = loop.Model, agentId = loop.AgentId,
        },
        SendEmailChainAction email => new
        {
            type = SendEmailChainAction.ActionType,
            recipient = email.Recipient,
            recipientName = email.RecipientName,
            subject = email.Subject,
            body = email.Body,
            attachmentPath = email.AttachmentPath,
        },
        SendSmsChainAction sms => new
        {
            type = SendSmsChainAction.ActionType,
            recipient = sms.Recipient,
            body = sms.Body,
        },
        _ => throw new InvalidOperationException($"Unsupported chain action '{action.Type}'."),
    };

    private static object? SerializeGate(ChainGate? gate) => gate switch
    {
        null => null,
        NoGate => null,
        WaitGate w => new { type = "wait", durationSeconds = w.Duration.TotalSeconds },
        ConditionGate c => new
        {
            type = "condition",
            expression = c.Expression,
            reviewQuestion = c.ReviewQuestion,
            elseBranch = c.ElseBranch?.Select(SerializeStage).ToList()
        },
        _ => null,
    };

    private static JobChain ToDomain(JobChainRow r) => JobChain.Rehydrate(
        r.Id, r.ProjectId, r.Name, r.Description, DeserializeStages(r.StagesJson), r.CreatedAt, r.UpdatedAt);

    /// <summary>
    /// Reads the stages JSON. Accepts:
    ///   - legacy flat array of job ids: <c>["id1","id2"]</c>
    ///   - array-of-arrays: <c>[["id1"],["id2"]]</c>
    ///   - array of objects with optional gate: <c>[{"jobs":["id1"],"gate":{...}}]</c>
    ///   - mixed: <c>[["id1"],{"jobs":["id2"],"gate":{...}}]</c>
    /// </summary>
    private static List<ChainStage> DeserializeStages(string stagesJson)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(stagesJson) ? "[]" : stagesJson);
        var root = doc.RootElement;
        var stages = new List<ChainStage>();
        foreach (var element in root.EnumerateArray())
        {
            stages.Add(DeserializeStageElement(element));
        }
        return stages;
    }

    private static ChainStage DeserializeStageElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            ChainStageRouting? routing = null;
			var expectsResponseTimeout = false;
            if (element.TryGetProperty("namedSdkStage", out var sdkStage))
            {
                if (sdkStage.ValueKind != JsonValueKind.Object
                    || !element.TryGetProperty("routingVersion", out var version)
                    || !version.TryGetInt32(out var value) || value is not (2 or 3)
                    || !element.TryGetProperty("routing", out var route)
                    || route.ValueKind != JsonValueKind.Object
                    || (routing = route.Deserialize<ChainStageRouting>()) is null)
                    throw new JsonException("Invalid named SDK stage; a supported route envelope is required.");
				expectsResponseTimeout = value == 3;
                element = sdkStage;
            }
            else if (element.TryGetProperty("routing", out _))
            {
                throw new JsonException("A named SDK stage must use the route envelope.");
            }
            var jobs = element.TryGetProperty("jobs", out var jobsElement)
                && jobsElement.ValueKind == JsonValueKind.Array
                ? jobsElement.EnumerateArray().Select(e => e.GetGuid()).ToList()
                : new List<Guid>();
            var action = element.TryGetProperty("action", out var actionElement)
                ? DeserializeActionElement(actionElement)
                : null;
			if (expectsResponseTimeout != (action is LoopChainAction { ResponseTimeoutSeconds: not null }))
				throw new JsonException("Inconsistent response deadline in SDK stage.");
            var gateObj = element.TryGetProperty("gate", out var g) ? DeserializeGateElement(g) : null;
            IReadOnlyList<ChainStage>? elseBranch = null;
            if (element.TryGetProperty("elseBranch", out var eb) && eb.ValueKind == JsonValueKind.Array)
            {
                elseBranch = eb.EnumerateArray().Select(DeserializeStageElement).ToList();
            }
            var policy = element.TryGetProperty("executionPolicy", out var policyElement) && policyElement.ValueKind == JsonValueKind.Object
                ? policyElement.Deserialize<StepExecutionPolicy>() : null;
            return new ChainStage(jobs, gateObj, elseBranch, action, policy, routing);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return new ChainStage(element.EnumerateArray().Select(e => e.GetGuid()));
        }
        // Legacy: a single guid
        return ChainStage.Of(element.GetGuid());
    }

    private static ChainAction? DeserializeActionElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("type", out var type))
        {
            return null;
        }
        return type.GetString() switch
        {
            ParallelWorkflowsChainAction.ActionType => new ParallelWorkflowsChainAction(JsonSerializer.Deserialize<ConditionalWorkflowBranch[]>(element.GetProperty("branches"))!, element.GetProperty("outputField").GetString()!),
            SubWorkflowChainAction.ActionType => new SubWorkflowChainAction(element.GetProperty("workflowId").GetGuid(), element.GetProperty("workflowName").GetString()!),
            ContainerBuildChainAction.ActionType => JsonSerializer.Deserialize<ContainerBuildChainAction>(element),
            ContainerRunChainAction.ActionType => JsonSerializer.Deserialize<ContainerRunChainAction>(element),
            VirtualMachineChainAction.ActionType => new VirtualMachineChainAction(
                element.GetProperty("imageProfile").GetString()!, element.GetProperty("command").GetString()!,
                element.GetProperty("outputField").GetString()!, element.GetProperty("memoryMb").GetInt32(),
                element.GetProperty("cpus").GetInt32(), element.GetProperty("timeoutSeconds").GetInt32(),
                element.GetProperty("allowNetwork").GetBoolean(),
                element.TryGetProperty("pauseForLogin", out var pause) && pause.GetBoolean(),
                element.TryGetProperty("loginProfileId", out var login) && login.ValueKind == JsonValueKind.String ? login.GetGuid() : null),
            QueryDataChainAction.ActionType => new QueryDataChainAction(element.GetProperty("sql").GetString()!, element.GetProperty("outputField").GetString()!),
            ScoringGateChainAction.ActionType => new ScoringGateChainAction(element.GetProperty("inputField").GetString()!, element.GetProperty("outputField").GetString()!, JsonSerializer.Deserialize<ScoreCriterion[]>(element.GetProperty("criteria"))!, element.GetProperty("passScore").GetDouble(), element.GetProperty("minimumConfidence").GetDouble(), element.GetProperty("stopOnFailure").GetBoolean()),
            RepeatFlowChainAction.ActionType => new RepeatFlowChainAction(element.GetProperty("untilCondition").GetString()!, element.GetProperty("maxAttempts").GetInt32()),
            LoopChainAction.HumanType or LoopChainAction.AgentType or LoopChainAction.TaskType or AgentStepMcp.PersistedActionType => new LoopChainAction(
                type.GetString() == AgentStepMcp.PersistedActionType ? LoopChainAction.TaskType : type.GetString()!,
                element.GetProperty("instructions").GetString() ?? "",
                element.GetProperty("responseField").GetString() ?? "",
                element.TryGetProperty("responseType", out var responseType) ? responseType.GetString() ?? LoopChainAction.TextResponse : LoopChainAction.TextResponse,
                element.TryGetProperty("agentProvider", out var agentProvider) ? agentProvider.GetString() : null,
                element.TryGetProperty("connectionId", out var connection) && connection.ValueKind == JsonValueKind.String ? connection.GetGuid() : null,
                element.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String ? model.GetString() : null,
                element.TryGetProperty("agentId", out var agentId) && agentId.ValueKind == JsonValueKind.String ? agentId.GetGuid() : null,
				element.TryGetProperty("responseTimeoutSeconds", out var timeout) && timeout.ValueKind != JsonValueKind.Null ? timeout.GetInt32() : null,
				element.TryGetProperty("onTimeoutStep", out var onTimeout) ? onTimeout.GetString() : null,
				mcp: type.GetString() == AgentStepMcp.PersistedActionType
					? element.GetProperty("mcp").Deserialize<AgentStepMcp>() ?? throw new InvalidOperationException("Missing persisted MCP tool restriction.")
					: null),
            SendEmailChainAction.ActionType => new SendEmailChainAction(
                element.TryGetProperty("recipient", out var recipient) ? recipient.GetString() ?? "" : "",
                element.TryGetProperty("recipientName", out var name) ? name.GetString() ?? "" : "",
                element.TryGetProperty("subject", out var subject) ? subject.GetString() ?? "" : "",
                element.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                element.TryGetProperty("attachmentPath", out var attachmentPath)
                    ? attachmentPath.GetString() ?? ""
                    : ""),
            SendSmsChainAction.ActionType => new SendSmsChainAction(
                element.TryGetProperty("recipient", out var smsRecipient) ? smsRecipient.GetString() ?? "" : "",
                element.TryGetProperty("body", out var smsBody) ? smsBody.GetString() ?? "" : ""),
            _ => throw new InvalidOperationException($"Unsupported persisted chain action '{type.GetString()}'."),
        };
    }

    private static ChainGate? DeserializeGateElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!element.TryGetProperty("type", out var typeProp))
        {
            return null;
        }
        var type = typeProp.GetString();
        return type switch
        {
            "wait" when element.TryGetProperty("durationSeconds", out var dur) => new WaitGate(TimeSpan.FromSeconds(dur.GetDouble())),
            "condition" when element.TryGetProperty("expression", out var expr) => DeserializeConditionGate(expr.GetString(), element),
            _ => NoGate.Instance,
        };
    }

    private static ConditionGate DeserializeConditionGate(string? expression, JsonElement element)
    {
        IReadOnlyList<ChainStage>? elseBranch = null;
        if (element.TryGetProperty("elseBranch", out var eb) && eb.ValueKind == JsonValueKind.Array)
        {
            elseBranch = eb.EnumerateArray().Select(DeserializeStageElement).ToList();
        }
        return new ConditionGate(expression ?? "", elseBranch,
            element.TryGetProperty("reviewQuestion", out var question) ? question.GetString() : null);
    }
}
