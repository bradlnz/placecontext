using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

/// <summary>
/// Define a chain: the named, ordered pipeline of jobs to run. <paramref name="StepJobIds"/> is the
/// backward-compatible flat form — one job id per (sequential) stage. To author a fan-out/fan-in
/// chain, pass <paramref name="Stages"/> instead: an ordered list of stages, each a list of job ids
/// that run in parallel when there is more than one (the stage right after a fan-out group is its
/// join). When <paramref name="Stages"/> is supplied it wins; <paramref name="StepJobIds"/> is
/// otherwise required so existing callers are unaffected.
/// <paramref name="StageGates"/> is an optional parallel list of gates, one per stage (null = no gate).
/// </summary>
public sealed record CreateJobChainCommand(
    Guid ProjectId, string Name, string? Description, IReadOnlyList<Guid> StepJobIds,
    IReadOnlyList<IReadOnlyList<Guid>>? Stages = null,
    IReadOnlyList<ChainGate?>? StageGates = null,
    IReadOnlyList<ChainAction?>? StageActions = null,
    IReadOnlyList<StepExecutionPolicy?>? StagePolicies = null,
    IReadOnlyList<ChainStageRouting?>? StageRoutings = null)
    : ICommand<JobChainView>;
