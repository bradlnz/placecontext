using System.Text.RegularExpressions;

namespace PlaceContext.Domain.ValueObjects;

/// <summary>Named, forward-only destinations for a workflow stage. A null target falls through.</summary>
public sealed record ChainStageRouting(string? Key, string? NextStep, string? ElseStep)
{
    public const string End = "$end";

    public static void Validate(IReadOnlyList<ChainStage> stages)
    {
        if (!stages.Any(stage => stage.Routing is not null))
            return;

        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < stages.Count; index++)
        {
            if (stages[index].Routing?.Key is not { } key) continue;
            if (key.Length > 120 || !Regex.IsMatch(key, @"\A[a-zA-Z][a-zA-Z0-9_.-]*\z"))
                throw new ArgumentException($"Invalid workflow step key '{key}'.");
            if (!indexes.TryAdd(key, index))
                throw new ArgumentException($"Duplicate workflow step key '{key}'.");
        }

        for (var index = 0; index < stages.Count; index++)
        {
            var stage = stages[index];
            if (stage.Routing is not { } routes) continue;
            if (routes.ElseStep is not null && (stage.Gate is not ConditionGate condition || string.IsNullOrWhiteSpace(condition.Expression)))
                throw new ArgumentException("An elseStep route requires a when condition.");
            if (routes.ElseStep is not null && (stage.ElseBranch is { Count: > 0 } || stage.Gate is ConditionGate { ElseBranch: { Count: > 0 } }))
                throw new ArgumentException("Choose an elseStep target or inline else stages, not both.");
            ValidateTarget(routes.NextStep, index);
            ValidateTarget(routes.ElseStep, index);
			if (stage.Action is LoopChainAction loop) ValidateTarget(loop.OnTimeoutStep, index);
        }

        void ValidateTarget(string? target, int index)
        {
            if (target is null or End) return;
            if (!indexes.TryGetValue(target, out var destination))
                throw new ArgumentException($"Unknown workflow step target '{target}'.");
            if (destination <= index)
                throw new ArgumentException($"Workflow step target '{target}' must be a later step.");
        }
    }
}
