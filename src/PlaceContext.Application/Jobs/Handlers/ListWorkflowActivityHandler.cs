using System.Text.Json;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Shared;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

public sealed class ListWorkflowActivityHandler(IChainRunRepository runs, IPermissionService permissions, IClock clock)
	: IQueryHandler<ListWorkflowActivityQuery, IReadOnlyList<WorkflowActivityView>>
{
	public async Task<IReadOnlyList<WorkflowActivityView>> HandleAsync(ListWorkflowActivityQuery query, CancellationToken ct = default)
	{
		if (!await permissions.HasAsync(Permission.ProjectsView, ct)
			|| !await permissions.HasAsync(Permission.ChainsManage, ct))
			return [];

		var canRespond = await permissions.HasAsync(Permission.JobsRun, ct);
		var take = Math.Clamp(query.Limit, 1, 25);
		var rows = await runs.ListProjectActivityAsync(query.ProjectId, canRespond, ct, take);

		var now = clock.UtcNow;
		var attention = rows.Where(row => row.Status == ChainRunStatus.AwaitingInput)
			.Select(row => HumanQuestion(row, now)).OfType<WorkflowActivityView>()
			.OrderBy(row => row.ResponseDeadline ?? DateTimeOffset.MaxValue).Take(take);
		var active = rows.Where(row => row.Status is ChainRunStatus.Running or ChainRunStatus.Waiting)
			.Take(take).Select(row => ToView(row));
		return attention.Concat(active).ToArray();
	}

	private static WorkflowActivityView? HumanQuestion(ChainRunActivity row, DateTimeOffset now)
	{
		if (row.InputRequestJson is not { } json) return null;

		try
		{
			if (JsonSerializer.Deserialize<ChainInputRequest>(json) is not { Kind: LoopChainAction.HumanType, SubmittedValues: null } request)
				return null;
			if (request.ResponseDeadline <= now) return null;

			var question = request.Instructions?.Trim();
			if (string.IsNullOrWhiteSpace(question)) question = "Review the workflow and respond.";
			if (question.Length > 160) question = question[..160] + "…";
			return ToView(row, question) with { ResponseDeadline = request.ResponseDeadline };
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static WorkflowActivityView ToView(ChainRunActivity row, string? question = null)
		=> new(row.RunId, row.WorkflowId, row.WorkflowName, row.Status, row.StartedAt, question);
}
