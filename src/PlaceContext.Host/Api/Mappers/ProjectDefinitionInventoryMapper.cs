using PlaceContext.Application.Dtos;

namespace PlaceContext.Host.Api;

internal static class ProjectDefinitionInventoryMapper
{
	public static ProjectDefinitionInventory ToResponse(ProjectSummaryView project, IReadOnlyList<JobView> jobs,
		IReadOnlyList<JobChainView> workflows) =>
		new("placecontext.io/v1", "ProjectDefinitionInventory", new(project.Id, project.Path, project.Name),
			jobs.OrderBy(job => job.Id).Select(job => new ProjectInventoryJob(job.Id, job.Name,
				job.MapSourceKind, job.ReduceSourceKind, job.ConcurrencyLimit, job.AllowNetworkEgress,
				job.AllowApiInvocation, job.RetryCount, job.RetryDelaySeconds)).ToArray(),
			workflows.OrderBy(workflow => workflow.Id).Select(workflow =>
				new ProjectInventoryWorkflow(workflow.Id, workflow.Name, workflow.Stages.Select(ToStage).ToArray())).ToArray());

	private static ProjectInventoryStage ToStage(JobChainStageView stage)
	{
		IReadOnlyList<Guid>? references = stage.Action switch
		{
			SubWorkflowChainActionView child => [child.WorkflowId],
			ParallelWorkflowsChainActionView parallel => parallel.Branches.Select(branch => branch.WorkflowId).ToArray(),
			_ => null,
		};
		return new(stage.Jobs.Select(job => job.JobId).ToArray(),
			stage.Routing?.Key, stage.Routing?.NextStep, stage.Routing?.ElseStep,
			stage.Gate switch { WaitGateView => "wait", ConditionGateView => "condition", null => null, _ => "other" },
			(stage.Gate as WaitGateView)?.DurationSeconds, stage.Action?.Type,
			references, (stage.ElseBranch ?? (stage.Gate as ConditionGateView)?.ElseBranch)?.Select(ToStage).ToArray());
	}
}
