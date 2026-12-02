using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

internal static class SubWorkflowValidation
{
	internal const int MaximumDepth = 8;

	internal static bool RequiresInteractiveExecution(ChainStage stage)
		=> stage.Gate is WaitGate || stage.Action is RepeatFlowChainAction
			|| stage.Action is VirtualMachineChainAction { PauseForLogin: true }
			|| stage.Action is LoopChainAction loop && loop.AgentProvider is not (LoopChainAction.AutomaticAgent or LoopChainAction.JevAgent);

	public static async Task ValidateAsync(JobChain root, IJobChainRepository chains, CancellationToken ct)
	{
		const string invalidGraph = "Sub-workflows cannot form a cycle or nest more than eight levels.";
		var heights = new Dictionary<Guid, int>();
		var visiting = new HashSet<Guid>();

		async Task<int> Visit(JobChain workflow)
		{
			if (visiting.Count >= MaximumDepth || !visiting.Add(workflow.Id))
				throw new InvalidOperationException(invalidGraph);

			var height = 1;
			var stages = new Stack<ChainStage>(workflow.Stages);
			while (stages.TryPop(out var stage))
			{
				if (workflow.Id != root.Id && RequiresInteractiveExecution(stage))
					throw new InvalidOperationException("Sub-workflows must run automatically. Put waits, repeats and requests for human input in the parent workflow.");
				foreach (var branch in stage.ElseBranch ?? (stage.Gate as ConditionGate)?.ElseBranch ?? [])
					stages.Push(branch);
				var childIds = stage.Action switch
				{
					SubWorkflowChainAction child => new[] { child.WorkflowId },
					ParallelWorkflowsChainAction parallel => parallel.Branches.Select(branch => branch.WorkflowId),
					_ => Enumerable.Empty<Guid>()
				};
				foreach (var childId in childIds)
				{
					if (!heights.TryGetValue(childId, out var childHeight))
					{
						var target = childId == root.Id ? root : await chains.GetByIdAsync(childId, ct)
							?? throw new InvalidOperationException("The sub-workflow no longer exists.");
						if (target.ProjectId != root.ProjectId)
							throw new InvalidOperationException("Sub-workflows must belong to the same project.");
						childHeight = await Visit(target);
					}
					height = Math.Max(height, 1 + childHeight);
					if (visiting.Count + childHeight > MaximumDepth)
						throw new InvalidOperationException(invalidGraph);
				}
			}

			visiting.Remove(workflow.Id);
			heights.Add(workflow.Id, height);
			return height;
		}
		await Visit(root);
	}
}
