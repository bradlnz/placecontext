using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Organization;
using PlaceContext.Infrastructure.Tenancy;

namespace PlaceContext.Infrastructure.Tests;

public sealed class MenuAuthorizationTests
{
    [Fact]
    public void Hosted_apps_and_databases_are_not_part_of_the_workflow_navigation()
    {
        Assert.DoesNotContain(MenuConfigService.WorkspaceCatalog, item => item.Id is "services" or "databases");
        Assert.Equal("Dashboard", Assert.Single(MenuConfigService.WorkspaceCatalog, item => item.Id == "build.chat").DefaultLabel);
        Assert.DoesNotContain(MenuConfigService.WorkspaceCatalog, item => item.Id == "dashboard");
        Assert.Contains(MenuConfigService.WorkspaceCatalog, item => item.Id == "chains");
    }

    [Fact]
    public void Default_navigation_groups_related_work_without_changing_their_routes()
    {
        var catalog = MenuConfigService.WorkspaceCatalog;
        var items = catalog.Select((item, index) => new ResolvedMenuItem(item.Id, item.DefaultLabel,
            item.Kind, item.HrefTemplate, item.Icon, item.DefaultSection, index, item.Parent)).ToArray();
        var grouped = MenuConfigService.GroupSections(items);
		Assert.Empty(grouped.Where(item => item.Kind == "group"));
		Assert.Equal(new[] { "chains", "project.agents", "jobs", "data" }, LinksIn("Build"));
		Assert.Equal(new[] { "queues", "observability", "artifacts" }, LinksIn("Operate"));
		Assert.Equal(new[] { "networking", "vault", "cluster", "settings" }, LinksIn("Configure"));
		Assert.Equal(new[] { "Build", "Operate", "Configure" }, grouped
			.Where(item => item.Parent is null && item.Section is not null)
			.Select(item => item.Section).Distinct());

		IEnumerable<string> LinksIn(string section) =>
			grouped.Where(item => item.Parent is null && item.Section == section).Select(item => item.Id);
        foreach (var item in items)
        {
            Assert.Equal(item.Href, Assert.Single(grouped, resolved => resolved.Id == item.Id).Href);
        }
        Assert.Null(Assert.Single(grouped, item => item.Id == "build.chat").Parent);
        Assert.Null(Assert.Single(grouped, item => item.Id == "data").Parent);
        Assert.DoesNotContain(grouped, item => item.Label == "Platform");
        Assert.Null(Assert.Single(grouped, item => item.Id == "project.agents").Parent);
        Assert.Equal(new[] { "schedules" },
            grouped.Where(item => item.Parent == "chains").Select(item => item.Id));
        Assert.Equal("jobs", Assert.Single(grouped, item => item.Id == "tests").Parent);
        Assert.Equal("settings", Assert.Single(grouped, item => item.Id == "project.events").Parent);
        Assert.DoesNotContain(grouped, item => item.Label == "Automation");
    }

    [Theory]
	[InlineData("schedules", "chains", "Workflows", "Build")]
	[InlineData("project.events", "settings", "Settings", "Configure")]
	public void A_permitted_child_remains_reachable_without_access_to_the_parent_page(string id, string parent, string label, string section)
    {
        var item = Assert.Single(MenuConfigService.WorkspaceCatalog, item => item.Id == id);
        var child = new ResolvedMenuItem(item.Id, item.DefaultLabel, item.Kind, item.HrefTemplate,
            item.Icon, item.DefaultSection, 0, item.Parent);
        var grouped = MenuConfigService.GroupSections([child]);
        var entry = Assert.Single(grouped, item => item.Id == parent);
        Assert.Equal(label, entry.Label);
        Assert.Equal(child.Href, entry.Href);
		Assert.Null(entry.Parent);
		Assert.Equal(section, entry.Section);
        Assert.Contains(child, grouped);
    }

    [Fact]
    public void Grouping_only_uses_visible_items_and_preserves_custom_labels_and_sections()
    {
        ResolvedMenuItem item = new("queues", "Incoming work", "link", "/project/test/queues", "queue", "Custom operations", 20);
        var grouped = MenuConfigService.GroupSections([item]);
        var group = Assert.Single(grouped, item => item.Kind == "group");
        Assert.Equal("Custom operations", group.Label);
        Assert.Equal(item with
        {
            Parent = group.Id
        }, Assert.Single(grouped, item => item.Kind == "link"));
        Assert.Empty(MenuConfigService.GroupSections([]));
    }

    [Theory]
    [InlineData("build.chat", Permission.ProjectsView)]
    [InlineData("jobs", Permission.JobsView)]
    [InlineData("chains", Permission.ChainsManage)]
    [InlineData("schedules", Permission.TriggersManage)]
    [InlineData("project.agents", Permission.ProjectsView)]
    [InlineData("data", Permission.DataRead)]
    [InlineData("project.events", Permission.EventsManage)]
    [InlineData("artifacts", Permission.ArtifactsView)]
    public void Menu_item_uses_the_same_section_permission_as_its_route(
        string itemId, string expectedPermission)
    {
        var item = Assert.Single(
            MenuConfigService.WorkspaceCatalog, item => item.Id == itemId);

        Assert.Equal(expectedPermission, item.RequiredPermission);
    }
}
