using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Build;
using PlaceContext.Application.Dtos;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;
public sealed partial class BuildChatTests
{
    [Theory]
    [InlineData("save_workflow")]
    [InlineData("create_data_pipeline")]
    public async Task Generated_workflow_opens_review_once_preserves_chat_and_refreshes_on_close(string tool)
    {
        await using var fixture = new Fixture();
        await fixture.SeedAsync();
        var workflow = new JobChainView(Guid.NewGuid(), fixture.ProjectId, "Generated review", null, [new([], Action: new QueryDataChainActionView("SELECT 1"))], DateTimeOffset.UtcNow);
        var dispatcher = new ToolDispatcher(fixture.ProjectId)
        {
            Workflow = workflow
        };
        var service = new PlaceContextService(dispatcher, null!, null!, null!);
        var navigation = new DashboardNavigation($"/project/{fixture.ProjectId}/dashboard");
        BuildChatViewModel CreateChat() => new(fixture.Store, fixture.Connections, null!, new(), new NoJs(), service, fixture.Permissions, navigation: navigation);
        var vm = CreateChat();
        await vm.LoadAsync(fixture.ProjectId);
        vm.Draft = "Keep my question";
        vm.Conversation.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Create a workflow" });
        AddWorkflowToolResult(vm, "saved", tool, tool == "create_data_pipeline" ? JsonSerializer.Serialize(new { WorkflowId = workflow.Id }) : JsonSerializer.Serialize(workflow));
        AddWorkflowToolResult(vm, "read-back", "get_workflow", JsonSerializer.Serialize(workflow));
        vm.Conversation.Status = BuildRunStatus.Running;
        await AutoPreviewForReviewAsync(vm);
        Assert.Null(vm.WorkflowReviewId);
        vm.Conversation.Status = BuildRunStatus.Completed;
        await AutoPreviewForReviewAsync(vm);
        Assert.Equal(workflow.Id, vm.WorkflowReviewId);
        Assert.Empty(navigation.Visits);
        var editor = new JobChainsViewModel(service, null!, fixture.Permissions, navigation);
        var resolvedChats = 0;
        var services = PageServices(vm).AddTransient(_ => ++resolvedChats == 1 ? vm : CreateChat()).AddSingleton(editor).AddSingleton(service).AddSingleton<IPermissionService>(fixture.Permissions).AddSingleton<IDispatcher>(dispatcher).AddSingleton<NavigationManager>(navigation).AddSingleton(new AssistantPageViewModel(new PortalUiState())).AddTransient<RunOutputViewModel>().AddAuthorizationCore(options => options.AddPolicy(Permission.TriggersManage, policy => policy.RequireAuthenticatedUser()));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            RenderFragment content = builder =>
            {
                builder.OpenComponent<PlaceContext.Host.Components.Pages.BuildChat>(0);
                builder.AddAttribute(1, "ProjectId", fixture.ProjectId);
                builder.CloseComponent();
            };
            var rendered = await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Value"] = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity("test")))), ["ChildContent"] = content }));
            var workspace = rendered.ToHtmlString();
            Assert.Contains("aria-label=\"Workflow canvas\"", workspace);
            var graph = workspace.IndexOf("aria-label=\"Workflow graph\"", StringComparison.Ordinal);
            var yaml = workspace.IndexOf("aria-label=\"Workflow YAML\"", StringComparison.Ordinal);
			var tabs = workspace.IndexOf("aria-label=\"Workflow editor tabs\"", StringComparison.Ordinal);
			var panel = workspace.IndexOf("aria-label=\"Workflow editor panel\"", StringComparison.Ordinal);
			Assert.True(graph >= 0 && graph < tabs && tabs < panel && panel < yaml);
			var definitionButton = workspace[tabs..workspace.IndexOf("</button>", tabs, StringComparison.Ordinal)];
			Assert.Contains(" Definition", definitionButton);
			Assert.Contains("aria-pressed=\"true\"", definitionButton);
            Assert.DoesNotContain("aria-label=\"Workflow details\"", workspace);
            Assert.Contains("aria-label=\"Workflow entry points\"", workspace);
            Assert.Contains("Use Run to start", workspace);
            Assert.True(editor.Embedded);
            Assert.Equal(workflow.Id, editor.EditChainId);
            Assert.Equal("Keep my question", vm.Draft);
            Assert.Empty(navigation.Visits);
            Assert.Equal(0, dispatcher.Commands);
            AddWorkflowToolResult(vm, "another-read", "get_workflow", JsonSerializer.Serialize(workflow));
            await AutoPreviewForReviewAsync(vm);
            Assert.Equal(workflow.Id, vm.WorkflowReviewId);
            dispatcher.Workflow = workflow with
            {
                Name = "Reviewed workflow"
            };
            await vm.CloseWorkflowReviewAsync();
            Assert.Null(vm.WorkflowReviewId);
            Assert.Equal("Reviewed workflow", vm.PreviewWorkflow?.Name);
            Assert.DoesNotContain("aria-label=\"Workflow canvas\"", rendered.ToHtmlString());
            await AutoPreviewForReviewAsync(vm);
            Assert.Null(vm.WorkflowReviewId);
            Assert.Equal("Keep my question", vm.Draft);
            AddWorkflowToolResult(vm, "saved-again", "save_workflow", JsonSerializer.Serialize(workflow));
            await AutoPreviewForReviewAsync(vm);
            Assert.Equal(workflow.Id, vm.WorkflowReviewId);
            vm.ClosePreview();
            Assert.Null(vm.WorkflowReviewId);
        });
        await vm.DisposePageAsync();
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("failed")]
    [InlineData("foreign-project")]
    [InlineData("denied")]
    [InlineData("previous-turn")]
    public async Task Review_does_not_open_for_reads_failed_saves_or_inaccessible_workflows(string scenario)
    {
        await using var fixture = new Fixture();
        await fixture.SeedAsync();
        var workflow = new JobChainView(Guid.NewGuid(), scenario == "foreign-project" ? Guid.NewGuid() : fixture.ProjectId, "Workflow", null, [], DateTimeOffset.UtcNow);
        var dispatcher = new ToolDispatcher(fixture.ProjectId)
        {
            Workflow = workflow
        };
        var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(), new(dispatcher, null!, null!, null!), fixture.Permissions);
        await vm.LoadAsync(fixture.ProjectId);
        if (scenario == "denied")
        {
            fixture.Permissions.Denied = Permission.ChainsManage;
        }

        AddWorkflowToolResult(vm, "result", scenario == "read-only" ? "get_workflow" : "save_workflow", scenario == "failed" ? "{\"error\":\"Save failed\"}" : JsonSerializer.Serialize(workflow));
        if (scenario == "previous-turn")
        {
            vm.Conversation.Messages.Add(new JsonObject { ["role"] = "user", ["content"] = "A different question" });
        }

        await AutoPreviewForReviewAsync(vm);
        Assert.Null(vm.WorkflowReviewId);
        await vm.DisposePageAsync();
    }

    private static void AddWorkflowToolResult(BuildChatViewModel vm, string callId, string tool, string result)
    {
        vm.Conversation.Messages.Add(new JsonObject { ["role"] = "assistant", ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = callId, ["function"] = new JsonObject { ["name"] = tool } }) });
        vm.Conversation.Messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = callId, ["content"] = result });
    }

    private static Task AutoPreviewForReviewAsync(BuildChatViewModel vm) => (Task)typeof(BuildChatViewModel).GetMethod("AutoPreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null)!;
}
