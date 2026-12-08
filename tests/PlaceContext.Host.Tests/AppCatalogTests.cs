using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlaceContext.Application.Billing;
using PlaceContext.Host.Apps;
using PlaceContext.Host.Components.Pages;

namespace PlaceContext.Host.Tests;

public sealed class AppCatalogTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Page_exposes_managed_metadata_only_on_cloud(bool managedHosting)
    {
        var catalog = Create(managedHosting, [new("notion", "Notion", "Docs")]);
        using var services = new ServiceCollection().AddLogging().AddSingleton(catalog).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<AppCatalogPage>()).ToHtmlString());

        Assert.Contains("PostgreSQL", html);
        Assert.Contains("OpenSearch", html);
        Assert.Contains("Your own MCP servers", html);
        Assert.Equal(managedHosting, html.Contains("Notion", StringComparison.Ordinal));
        Assert.Equal(managedHosting, html.Contains("doesn&#x27;t connect it", StringComparison.Ordinal)
            || html.Contains("doesn't connect it", StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_paginates_over_two_thousand_entries_and_searches_all_pages()
    {
        var entries = Enumerable.Range(1, 2050).Select(n => new ManagedAppEntry($"app-{n}", $"App {n:D4}", "Demo"));
        var catalog = Create(true, entries);
        var lastPage = catalog.Search(null, int.MaxValue, out var total);
        Assert.Equal(2050, total);
        Assert.Equal("app-2050", lastPage[^1].Id);
        Assert.Equal("app-2050", Assert.Single(catalog.Search("  app 2050 ", 0, out total)).Id);
        Assert.Equal(1, total);
    }

    [Fact]
    public void Catalog_ignores_invalid_entries_and_does_not_count_duplicate_ids_twice()
    {
        ManagedAppEntry calendar = new("calendar", "Calendar", "Scheduling");
        var catalog = Create(true, [calendar, calendar, new("bad/id", "Invalid", "Test"),
            new("tasks", "Tasks", "Planning"), new("TASKS", "Conflicting", "Planning")]);

        Assert.Equal(calendar, Assert.Single(catalog.Search("scheduling", 0, out var total)));
        Assert.Equal(1, total);
        Assert.Equal(1, catalog.ManagedCount);
    }

    private static AppCatalog Create(bool managedHosting, IEnumerable<ManagedAppEntry> entries)
    {
        var values = entries.SelectMany((app, index) => new Dictionary<string, string?>
        {
            [$"PlaceContext:SaaS:AppCatalog:{index}:Id"] = app.Id,
            [$"PlaceContext:SaaS:AppCatalog:{index}:Name"] = app.Name,
            [$"PlaceContext:SaaS:AppCatalog:{index}:Category"] = app.Category
        });
        return new(Options.Create(new RunBillingDeploymentOptions { ManagedHosting = managedHosting }),
            new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }
}
