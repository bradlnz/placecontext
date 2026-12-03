using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.Logging;
using PlaceContext.Host.Components.Shared;

namespace PlaceContext.Host.Tests;

#pragma warning disable BL0006 // Exercise real component render lifecycle.
internal sealed class WorkflowRunArtifactTabTestRenderer(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
{
	public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

	public int Add() => AssignRootComponentId(new CascadingValue<Task<AuthenticationState>>());

	public string? TabContent { get; set; }

	public Task Render(int root, Guid project, Task<AuthenticationState> authentication, string content)
	{
		TabContent = null;
		return RenderRootComponentAsync(root, ParameterView.FromDictionary(new Dictionary<string, object?>
		{
			["Value"] = authentication,
			["ChildContent"] = (RenderFragment)(builder =>
			{
				builder.OpenComponent<WorkflowRunArtifactTabGate>(0);
				builder.AddAttribute(1, "ProjectId", project);
				builder.AddAttribute(2, "ChildContent", (RenderFragment)(_ => TabContent = content));
				builder.CloseComponent();
			})
		}));
	}

	protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;

	protected override void HandleException(Exception exception) => throw exception;
}
#pragma warning restore BL0006
