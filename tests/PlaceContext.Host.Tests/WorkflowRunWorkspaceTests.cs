using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Jobs;
using PlaceContext.Domain.ValueObjects;
using PlaceContext.Host.Components.Models;
using PlaceContext.Host.Components.Shared;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
	[Fact]
	public async Task WorkflowRunWorkspace_only_reads_artifacts_on_demand_and_preserves_selected_run()
	{
		await using var f = new Fixture();
		await f.SeedAsync();
		using var scope = f.Provider.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var now = DateTimeOffset.UtcNow;
		var file = new RunArtifactLinkRow
		{
			Id = Guid.NewGuid(), ProjectId = f.ProjectId, JobId = Guid.NewGuid(), RunId = Guid.NewGuid(),
			Kind = "RawBundle", Title = "Report.pdf", ContentType = "application/pdf", SizeBytes = 321, CreatedAt = now
		};
		db.RunArtifacts.Add(file);
		await db.SaveChangesAsync();
		var step = new ChainStepRunView(0, 0, 0, file.JobId, "Prepare", file.RunId, "Succeeded", now, now, Output: """{"status":"ready"}""");
		var run = new ChainRunView(Guid.NewGuid(), Guid.NewGuid(), "Quarterly report", "Succeeded", [step], "{}", now, now)
			{ ProjectId = f.ProjectId };
		var dispatch = new ToolDispatcher(f.ProjectId)
		{
			Artifacts = [new(file.Id, file.RunId, PostJobActionKind.RawBundle, file.Title, file.ContentType, file.SizeBytes, now)]
		};
		var reader = new ArtifactReader(new EfRunArtifactLinkRepository(db), null!);
		var vm = new JobChainsViewModel(new(dispatch, null!, null!, null!), null!, f.Permissions, new WorkflowTestNavigation(), artifactReader: reader);
		await vm.LoadPageAsync(f.ProjectId, chainId: null);
		await vm.OpenChainRunAsync(run);
		Assert.Equal(WorkflowRunTab.Overview, vm.RunTab);
		Assert.Empty(vm.RunArtifacts);
		Assert.Equal(0, dispatch.ArtifactReads);
		Assert.Null(vm.StepRunDetail);
		Assert.True(vm.HasRunTab(WorkflowRunTab.Outputs));
		Assert.True(vm.HasRunTab(WorkflowRunTab.Logs));
		Assert.False(vm.HasRunTab(WorkflowRunTab.History));

		await vm.SelectRunTabAsync(WorkflowRunTab.Artifacts);
		Assert.Equal(1, dispatch.ArtifactReads);
		Assert.Equal(file.Id, Assert.Single(vm.RunArtifacts).Id);
		Assert.Null(vm.SelectedRunArtifact);
		await vm.PreviewRunArtifactAsync(Guid.NewGuid());
		Assert.Null(vm.SelectedRunArtifact);
		await vm.PreviewRunArtifactAsync(file.Id);
		Assert.Equal(file.Id, vm.SelectedRunArtifact?.Id);
		Assert.Equal(run.Id, vm.OpenRun?.Id);

		var html = await RenderRunArtifactsAsync(vm);
		Assert.Contains("dc-run-list dccard run-artifact-list", html);
		Assert.Contains("dc-run-row run-artifact-row", html);
		Assert.Contains("dc-run-name", html);
		Assert.Contains("run-artifact-marker", html);
		Assert.Contains("aria-label=\"Preview Report.pdf\"", html);
		Assert.Contains("321 bytes", html);
		Assert.Contains($"/runs/{file.RunId}/artifacts/{file.Id}", html);
		Assert.Contains("data-pc-pdf", html);

		await vm.SelectRunTabAsync(WorkflowRunTab.Timeline);
		Assert.Equal(run.Id, vm.OpenRun?.Id);
		Assert.Empty(vm.RunArtifacts);
		Assert.Null(vm.SelectedRunArtifact);

		f.Permissions.Denied = Permission.ArtifactsView;
		await vm.SelectRunTabAsync(WorkflowRunTab.Artifacts);
		Assert.Equal(1, dispatch.ArtifactReads);
		Assert.Empty(vm.RunArtifacts);
		Assert.Null(vm.SelectedRunArtifact);
		f.Permissions.Denied = null;
		await vm.LoadRunArtifactsAsync();
		file.ProjectId = Guid.NewGuid();
		await db.SaveChangesAsync();
		await vm.PreviewRunArtifactAsync(file.Id);
		Assert.Null(vm.SelectedRunArtifact);
		Assert.NotNull(vm.RunArtifactPreviewError);
		vm.CloseChainRun();
		Assert.Equal(WorkflowRunTab.Overview, vm.RunTab);
	}
	[Fact]
	public async Task WorkflowRunWorkspace_shows_artifact_empty_state_without_job_backed_steps()
	{
		await using var f = new Fixture();
		await f.SeedAsync();
		var now = DateTimeOffset.UtcNow;
		var run = new ChainRunView(Guid.NewGuid(), Guid.NewGuid(), "Empty workflow", "Succeeded", [], null, now, now)
			{ ProjectId = f.ProjectId };
		var dispatch = new ToolDispatcher(f.ProjectId);
		var vm = new JobChainsViewModel(new(dispatch, null!, null!, null!), null!, f.Permissions, new WorkflowTestNavigation());
		await vm.LoadPageAsync(f.ProjectId, chainId: null);
		await vm.OpenChainRunAsync(run);

		Assert.True(vm.HasRunTab(WorkflowRunTab.Artifacts));
		Assert.False(vm.HasRunTab(WorkflowRunTab.Logs));
		await vm.SelectRunTabAsync(WorkflowRunTab.Artifacts);
		Assert.Equal(WorkflowRunTab.Artifacts, vm.RunTab);
		Assert.Equal(0, dispatch.ArtifactReads);

		var html = await RenderRunArtifactsAsync(vm);
		Assert.Contains("run-artifact-empty", html);
		Assert.Contains("No artifacts yet", html);
		Assert.Contains("Refresh files", html);
		Assert.DoesNotContain("Close preview", html);
	}

	private static async Task<string> RenderRunArtifactsAsync(JobChainsViewModel vm)
	{
		await using var provider = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime, NoJs>().BuildServiceProvider();
		await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
		return await renderer.Dispatcher.InvokeAsync(async () =>
			(await renderer.RenderComponentAsync<WorkflowRunArtifacts>(ParameterView.FromDictionary(
				new Dictionary<string, object?> { ["Vm"] = vm }))).ToHtmlString());
	}
}
