using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Features;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Host.Api;
using PlaceContext.Host.Auth;
using PlaceContext.Host.Controllers.Api;

namespace PlaceContext.Host.Tests;

public sealed class ProjectDefinitionInventoryTests
{
	[Fact]
	public async Task Inventory_is_project_scoped_and_allowlisted()
	{
		const string sentinel = "private-sentinel-not-for-export";
		var projectId = Guid.NewGuid();
		var jobId = Guid.NewGuid();
		var workflowId = Guid.NewGuid();
		var job = new JobView(jobId, projectId, "Feasibility", sentinel, "code",
			null, "python", sentinel, null, [new("main.py", sentinel)], 1, [sentinel],
			new Dictionary<string, string> { ["API_KEY"] = sentinel }, "code",
			null, "python", sentinel, null, [], new Dictionary<string, string> { ["TOKEN"] = sentinel },
			4, [0], [], false, false, [new("input", sentinel)], [], JobReturnType.Json,
			null, 0, 0, [Guid.NewGuid()], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
		var workflow = new JobChainView(workflowId, projectId, "Check site", sentinel,
			[
				new([], new ConditionGateView("eq:approval:" + sentinel, ReviewQuestion: sentinel),
					ElseBranch: [new([new(jobId, job.Name)], new WaitGateView(20))],
					Action: new LoopChainActionView("agentInput", sentinel, sentinel, Model: sentinel),
					Routing: new("review", "work", "$end")),
				new([new(jobId, job.Name)], Routing: new("work", "$end", null)),
			], DateTimeOffset.UtcNow);
		var dispatch = new ReadOnlyQueries(projectId, job, workflow);
		var controller = CreateController(dispatch);

		var result = Assert.IsType<ProjectDefinitionInventory>(
			Assert.IsType<OkObjectResult>((await controller.DefinitionInventory(projectId)).Result).Value);
		Assert.Equal(projectId, result.Project.Id);
		Assert.Equal(jobId, Assert.Single(result.Jobs).Id);
		Assert.Equal(workflowId, Assert.Single(result.Workflows).Id);
		var stages = result.Workflows[0].Stages;
		Assert.Equal("review", stages[0].Key);
		Assert.Equal("agentInput", stages[0].ActionKind);
		Assert.Equal(20, Assert.Single(stages[0].ElseStages!).DelaySeconds);
		Assert.Equal(jobId, Assert.Single(stages[1].JobIds));
		var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
		Assert.DoesNotContain(sentinel, json);
		Assert.DoesNotContain("mapEnv", json);
		Assert.DoesNotContain("connectionId", json);
		Assert.DoesNotContain("updatedAt", json);
		Assert.Equal(3, dispatch.Calls);
	}

	[Fact]
	public async Task Missing_project_does_not_query_definitions_and_route_is_authenticated()
	{
		var dispatch = new ReadOnlyQueries(Guid.NewGuid(), null, null);
		var response = await CreateController(dispatch).DefinitionInventory(Guid.NewGuid());
		Assert.IsType<NotFoundResult>(response.Result);
		Assert.Equal(1, dispatch.Calls);

		var route = typeof(ProjectsController).GetMethod(nameof(ProjectsController.DefinitionInventory))!;
		Assert.Equal("{id:guid}/definition-inventory", Assert.Single(route.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>()).Template);
		var policies = route.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().Select(a => a.Policy);
		Assert.Contains(Permission.ProjectsView, policies);
		Assert.Contains(Permission.JobsView, policies);
		Assert.Contains(Permission.ChainsManage, policies);
		Assert.Contains(typeof(ProjectsController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>(),
			a => a.AuthenticationSchemes == ApiKeyAuthenticationHandler.SchemeName);
	}

	private static ProjectsController CreateController(ReadOnlyQueries dispatcher) =>
		new(new PlaceContextService(dispatcher, null!, null!, null!))
		{
			ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
		};

	private sealed class ReadOnlyQueries(Guid projectId, JobView? job, JobChainView? workflow) : IDispatcher
	{
		public int Calls { get; private set; }

		public Task<T> Send<T>(ICommand<T> command, CancellationToken ct = default) => throw new InvalidOperationException();

		public Task<T> Query<T>(IQuery<T> query, CancellationToken ct = default)
		{
			Calls++;
			object? result = query switch
			{
				GetProjectByIdQuery item when item.ProjectId == projectId => new ProjectSummaryView(projectId, "Example project", "/project", "Registered", false, 0, 0, 0),
				GetProjectByIdQuery => null,
				ListJobsQuery item when item.ProjectId == projectId => new[] { job! },
				ListJobChainsQuery item when item.ProjectId == projectId => new[] { workflow! },
				_ => throw new InvalidOperationException("Unexpected inventory query."),
			};
			return Task.FromResult((T)result!);
		}
	}
}
