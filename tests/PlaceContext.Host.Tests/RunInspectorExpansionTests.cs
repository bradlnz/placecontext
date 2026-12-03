using PlaceContext.Host.Components.Models;

namespace PlaceContext.Host.Tests;

public sealed class RunInspectorExpansionTests
{
	[Fact]
	public void New_content_expands_but_an_unchanged_or_smaller_refresh_does_not_reopen()
	{
		var run = Guid.NewGuid();
		var pane = new RunInspectorExpansion();

		Assert.False(pane.Observe(run, WorkflowRunTab.Artifacts, null));
		Assert.True(pane.Observe(run, WorkflowRunTab.Artifacts, 1));
		Assert.True(pane.IsExpanded);
		pane.Toggle();

		Assert.False(pane.Observe(run, WorkflowRunTab.Artifacts, null));
		Assert.False(pane.Observe(run, WorkflowRunTab.Artifacts, 0));
		Assert.False(pane.Observe(run, WorkflowRunTab.Artifacts, 1));
		Assert.False(pane.IsExpanded);
		Assert.True(pane.Observe(run, WorkflowRunTab.Artifacts, 2));
		Assert.True(pane.IsExpanded);
	}

	[Fact]
	public void Expanding_a_preview_does_not_carry_the_layout_to_another_tab_or_run()
	{
		var run = Guid.NewGuid();
		var pane = new RunInspectorExpansion();
		pane.Observe(run, WorkflowRunTab.Artifacts, 1);
		pane.Expand();
		Assert.True(pane.IsExpandedFor(run, WorkflowRunTab.Artifacts));
		Assert.False(pane.IsExpandedFor(run, WorkflowRunTab.Outputs));

		Assert.True(pane.Observe(run, WorkflowRunTab.Outputs, 20));
		Assert.False(pane.IsExpanded);
		pane.Toggle();

		Assert.True(pane.Observe(Guid.NewGuid(), WorkflowRunTab.Outputs, 300));
		Assert.False(pane.IsExpanded);
	}
}
