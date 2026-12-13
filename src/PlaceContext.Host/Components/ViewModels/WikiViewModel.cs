using PlaceContext.Host.Wiki;

namespace PlaceContext.Host.Components.ViewModels;

public sealed class WikiViewModel(PortalUiState ui, IConfiguration? configuration = null) : PageViewModel
{
    private bool ExternalCloud => CloudTenantExperience.IsEnabled(configuration);
    private static readonly HashSet<string> SelfHostedArticles = new(StringComparer.OrdinalIgnoreCase)
        { "setup", "cluster-and-nodes", "sso-and-oauth" };
    private static readonly WikiArticle CloudGettingStarted = new("getting-started", "Getting started with Cloud",
        "Create a project and start working with your data.",
        "<h1>Getting started with Cloud</h1><p>Open <a href='/onboarding'>Get started</a> to create your first project. Projects organize your data, workflows and agents.</p>" +
        "<h2>Connect your tools</h2><p>Add data sources and optional model providers in your workspace. Use scoped <a href='/settings/api-tokens'>API tokens</a> for trusted automation.</p>" +
        "<h2>Your account</h2><p>Open <a href='/settings/cloud'>Cloud account and billing</a> for your subscription, or <a href='/settings/authentication'>company sign-in settings</a>. Hosting and infrastructure are managed by PlaceContext.</p>" +
        "<h2>Move your work</h2><p><a href='/settings/backup'>Import and export</a> lets you move workspace definitions and job code. An export does not include all hosted data or run history.</p>");
    public IReadOnlyList<WikiArticle> Articles => !ExternalCloud ? WikiLibrary.Articles
        : WikiLibrary.Articles.Where(article => !SelfHostedArticles.Contains(article.Slug))
            .Select(article => article.Slug == "getting-started" ? CloudGettingStarted : article).ToArray();
    public WikiArticle? Article
    {
        get; private set;
    }
    public bool TocOpen
    {
        get; private set;
    }

    public string ArticleRoute(WikiArticle article) => PageRoutes.WikiArticle(article.Slug);

    public void SetParameters(string? slug)
    {
        Article = ExternalCloud && (slug is null || slug == "getting-started" || SelfHostedArticles.Contains(slug))
            ? CloudGettingStarted : slug is null ? Articles.FirstOrDefault() : Articles.FirstOrDefault(article => article.Slug == slug);
        TocOpen = false;
        ui.Set("Wiki", Article?.Title ?? "platform documentation");
    }

    public void ToggleContents()
    {
        TocOpen = !TocOpen;
        NotifyStateChanged();
    }

    public void CloseContents()
    {
        TocOpen = false;
        NotifyStateChanged();
    }
}
