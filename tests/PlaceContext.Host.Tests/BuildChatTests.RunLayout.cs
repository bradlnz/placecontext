using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Reflection;
using PlaceContext.Application;
using PlaceContext.Application.Dtos;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Workload;

namespace PlaceContext.Host.Tests;
public sealed partial class BuildChatTests
{
    [Fact]
    public async Task Queued_run_keeps_the_workflow_canvas_visible_until_execution_starts()
    {
        await using var fixture = new Fixture();
        await fixture.SeedAsync();
        var workflow = new JobChainView(Guid.NewGuid(), fixture.ProjectId, "Review", null, [new([new(Guid.NewGuid(), "Inspect input")])], DateTimeOffset.UtcNow);
        var queue = new SubmissionQueue(fixture.ProjectId, workflow.Id);
        var dispatcher = new ToolDispatcher(fixture.ProjectId)
        {
            Workflow = workflow
        };
        var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), fixture.Permissions, submissions: queue);
        await vm.LoadAsync(fixture.ProjectId, runId: queue.Receipt.ChainRunId, submissionId: queue.Receipt.TrackingId);
        var services = PageServices(vm);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<PlaceContext.Host.Components.Pages.BuildChat>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = fixture.ProjectId, ["RunId"] = queue.Receipt.ChainRunId, ["SubmissionId"] = queue.Receipt.TrackingId }))).ToHtmlString());
        Assert.True(vm.ShowRunLogs);
        Assert.Contains("preview-canvas", html);
        Assert.Contains("Inspect input", html);
        Assert.Contains("Logs will appear when the workflow starts", html);
        vm.CloseWorkspace();
        Assert.False(vm.ShowRunLogs);
        Assert.Null(vm.PreviewWorkflow);
        await vm.DisposePageAsync();
    }

    [Theory]
    [InlineData("Running", "Succeeded")]
    [InlineData("Waiting", "Failed")]
    [InlineData("Retrying", "Cancelled")]
    [InlineData("AwaitingInput", "Succeeded")]
    public async Task Active_run_shows_canvas_beside_logs_and_restores_chat_on_completion(string status, string completedStatus)
    {
        await using var fixture = new Fixture();
        await fixture.SeedAsync();
        var now = DateTimeOffset.UtcNow;
        var step = new ChainStepRunView(0, 0, 0, Guid.NewGuid(), "Inspect input", Guid.NewGuid(), "Running", now, null);
        var run = new ChainRunView(Guid.NewGuid(), Guid.NewGuid(), "Review", status, [step], null, now, null)
        {
            ProjectId = fixture.ProjectId
        };
        var dispatcher = new ToolDispatcher(fixture.ProjectId)
        {
            Run = run,
            Workflow = new(run.ChainId, fixture.ProjectId, "Review", null, [new([new(step.JobId, step.JobName)])], now),
            JobRun = new(step.RunId!.Value, step.JobId, fixture.ProjectId, "Running", now, null, [new(0, 0, "Running", null, "Processing input", [])], null, null!)
        };
        var service = new PlaceContextService(dispatcher, null!, null!, null!);
        var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(), service, fixture.Permissions);
        await vm.LoadAsync(fixture.ProjectId, runId: run.Id);
        vm.Draft = "Keep this question";
        typeof(BuildChatViewModel).GetProperty(nameof(vm.HumanInputNotice))!.SetValue(vm, "Response submitted. The workflow is continuing.");
        var services = PageServices(vm).AddTransient(_ => new ChainPipelineViewModel(service)).AddTransient(_ => new JobRunLogsViewModel(new InMemoryWorkloadOutputBuffer())).AddTransient<ArtifactDownloadViewModel>().AddTransient<RunOutputViewModel>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<PlaceContext.Host.Components.Pages.BuildChat>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["ProjectId"] = fixture.ProjectId, ["RunId"] = run.Id }));
            var html = rendered.ToHtmlString();
            Assert.True(vm.ShowRunLogs);
            Assert.Contains("role=\"tablist\" aria-label=\"Workflow activity\"", html);
            Assert.Contains("role=\"tab\" aria-selected=\"true\"", html);
            Assert.Contains($"role=\"tabpanel\" aria-labelledby=\"{vm.ViewId}-logs-tab\"", html);
            Assert.Contains("run-canvas", html);
            Assert.Contains("Processing input", html);
            Assert.DoesNotContain("aria-label=\"Workflow run steps\"", html);
            Assert.True(html.IndexOf("aria-label=\"Workflow logs\"", StringComparison.Ordinal) < html.IndexOf("id=\"" + vm.ViewId + "-workspace\"", StringComparison.Ordinal));
            Assert.Contains("hidden class=\"chat-messages\"", html);
            vm.ShowRunChat(true);
            Assert.False(vm.ShowRunLogs);
            Assert.Contains("Response submitted. The workflow is continuing.", rendered.ToHtmlString());
            Assert.DoesNotContain("hidden class=\"chat-messages\"", rendered.ToHtmlString());
            Assert.Contains($"role=\"tabpanel\" aria-labelledby=\"{vm.ViewId}-chat-tab\"", rendered.ToHtmlString());
            Assert.Contains("run-canvas", rendered.ToHtmlString());
            var component = new PlaceContext.Host.Components.Pages.BuildChat();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var componentType = component.GetType();
            componentType.GetProperty("Vm", flags)!.SetValue(component, vm);
            var context = new WebElementReferenceContext(new NoJs());
            componentType.GetField("_logsTab", flags)!.SetValue(component, new ElementReference("logs", context));
            componentType.GetField("_chatTab", flags)!.SetValue(component, new ElementReference("chat", context));
            foreach (var(key, logsSelected)in new[]
            {
                ("ArrowLeft", true),
                ("ArrowRight", false),
                ("Home", true),
                ("End", false),
                ("Tab", false)
            }

            )
            {
                await (Task)componentType.GetMethod("OnRunTabKeyDownAsync", flags)!.Invoke(component, [new KeyboardEventArgs { Key = key }])!;
                Assert.Equal(logsSelected, vm.ShowRunLogs);
            }

            await vm.SelectPreviewStepAsync(step);
            Assert.True(vm.ShowRunLogs);
            dispatcher.Run = run with
            {
                Status = completedStatus,
                FinishedAt = now.AddSeconds(1)
            };
            await vm.RefreshPreviewRunAsync();
            Assert.False(vm.PreviewRunActive);
            Assert.False(vm.ShowRunLogs);
            html = rendered.ToHtmlString();
            Assert.DoesNotContain("hidden class=\"chat-messages\"", html);
            Assert.DoesNotContain("aria-label=\"Workflow logs\"", html);
            Assert.Contains("aria-label=\"Workflow result\"", html);
            Assert.DoesNotContain("Response submitted. The workflow is continuing.", html);
            Assert.Equal("Keep this question", vm.Draft);
        });
        await vm.DisposePageAsync();
    }
}
