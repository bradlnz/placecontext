using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlaceContext.Application;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Build;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Jobs;
using PlaceContext.Application.Features;
using PlaceContext.Host.Components.ViewModels;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Host.Tests;

public sealed partial class BuildChatTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dashboard_without_a_selected_model_shows_live_job_metrics_and_preserves_saved_tiles(bool noConnections)
    {
        await using var fixture = new Fixture();
        await fixture.SeedAsync();
        if (noConnections)
        {
            using var scope = fixture.Provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.ModelConnections.SingleAsync()).Enabled = false;
            await db.SaveChangesAsync();
        }
        var savedChart = new DashboardChart(new ChartSpec("bar", "Saved chart", ["Running"], [new("Runs", [1])]).ToJson(), "Saved job chart") { Live = true };
        await fixture.Store.SaveSettingsAsync(fixture.ProjectId, new() { Charts = [savedChart] });
        var dispatcher = new ToolDispatcher(fixture.ProjectId);
        dispatcher.Counts["Failed"] = 2;
        dispatcher.Counts["Succeeded"] = 7;
        var counting = new RunChartCountingDispatcher(dispatcher);
        var vm = new BuildChatViewModel(fixture.Store, fixture.Connections, null!, new(), new NoJs(),
            new PlaceContextService(counting, null!, null!, null!), fixture.Permissions);
        await vm.LoadAsync(fixture.ProjectId);
        vm.Conversation.Model = "";
        var readsBeforeRefresh = counting.CountReads;
        var visibleMetricsAtRender = new List<bool>();
        vm.Attach(() =>
        {
            visibleMetricsAtRender.Add(vm.JobMetrics is not null);
            return Task.CompletedTask;
        });
        await vm.RefreshDashboardChartsAsync();
        vm.Detach();
        Assert.Equal(readsBeforeRefresh + 1, counting.CountReads);
        Assert.True(Assert.Single(visibleMetricsAtRender));
        Assert.False(vm.HasSelectedModel);
        Assert.False(vm.CanStartChat);
        Assert.Empty(vm.DashboardTileKeys);
        Assert.Equal(savedChart, Assert.Single(vm.Tiles.Charts));
		var snapshot = Assert.IsType<PlaceContext.Host.Components.Models.DashboardJobMetrics>(vm.JobMetrics);
		Assert.Equal((3, 0, 7, 2), (snapshot.Running, snapshot.Queued, snapshot.Succeeded, snapshot.Failed));
		Assert.Equal(9, snapshot.OutcomeCount);
        Assert.Equal(noConnections ? "/settings/models" : $"/project/{fixture.ProjectId}/dashboard/settings/agent", vm.AddModelHref);

        await using var provider = PageServices(vm).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<PlaceContext.Host.Components.Pages.BuildChat>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["ProjectId"] = fixture.ProjectId }))).ToHtmlString());
        Assert.Contains("Add a model", html);
		Assert.Contains("Work right now", html);
		Assert.Contains("Job outcomes", html);
		Assert.Contains("Last 24 hours", html);
		Assert.Contains("width: 77.78%", html);
		Assert.Contains("width: 22.22%", html);
		Assert.DoesNotContain("pc-chart", html);
        Assert.DoesNotContain("dashboard-drag-handle", html);
        Assert.DoesNotContain("dashboard-resize", html);

        dispatcher.Counts.Clear();
        readsBeforeRefresh = counting.CountReads;
        await vm.RefreshDashboardChartsAsync();
        Assert.Equal(readsBeforeRefresh + 1, counting.CountReads);
		Assert.Equal(0, vm.JobMetrics!.OutcomeCount);
		Assert.False(vm.JobMetricsUnavailable);
        fixture.Permissions.Denied = Permission.JobsView;
        readsBeforeRefresh = counting.CountReads;
        await vm.RefreshDashboardChartsAsync();
        Assert.Equal(readsBeforeRefresh, counting.CountReads);
		Assert.Null(vm.JobMetrics);
		Assert.True(vm.JobMetricsUnavailable);
        fixture.Permissions.Denied = null;
        Assert.Equal(savedChart, Assert.Single((await fixture.Store.GetSettingsAsync(fixture.ProjectId)).Charts));
        Assert.Empty(vm.Conversation.Messages);
        Assert.Equal(0, dispatcher.Commands);
        if (!noConnections)
        {
            vm.Conversation.Model = "test";
            await vm.RefreshDashboardChartsAsync();
            Assert.True(vm.HasSelectedModel);
            Assert.Same(vm.Tiles, vm.DisplayedTiles);
            Assert.NotNull(vm.DashboardChartResults[savedChart.Id].Spec);
        }
        await vm.DisposePageAsync();
    }

    private sealed class RunChartCountingDispatcher(IDispatcher inner) : IDispatcher
    {
        public int CountReads { get; private set; }

        public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default)
            => inner.Send(command, ct);

        public Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default)
        {
            if (query is GetProjectRunCountsQuery) CountReads++;
            return inner.Query(query, ct);
        }
    }
}
