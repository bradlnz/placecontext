# PlaceContext Cloud app catalog

**Status:** Discovery preview. No managed app is connected or executable by this
feature. The 2,000+ app goal is a launch target, not a count of available
PlaceContext integrations.

## Two editions, one workflow engine

| | Self-hosted | PlaceContext Cloud |
| --- | --- | --- |
| Bundled connections | Start with PostgreSQL and OpenSearch; keep administrator-configured MCP servers. | Keep the same connections. |
| Managed apps | No hosted catalog or broker dependency. | Target 2,000+ distinct, connectable apps through a managed provider. |
| Data | Customer operates the instance and its databases. | Start with a dedicated instance, worker identity and workflow database per customer; separate business data, hosted by default or explicitly connected to customer-managed PostgreSQL. |

The admin-only **Settings → App catalog** shows built-in connection links.
When the existing server-only `PlaceContext:SaaS:ManagedHosting` setting is
true, it can also show operator-approved catalog metadata. Self-hosted installs
ignore this metadata even when it is present. The page does not call the
provider, accept endpoint URLs, hold credentials or authorize execution.

For a disposable managed-mode preview, set this subsection in server
configuration and restart the host. The example is fictional:

```json
{
  "PlaceContext": {
    "SaaS": {
      "AppCatalog": [
        { "Id": "example-docs", "Name": "Example Docs", "Category": "Productivity" }
      ]
    }
  }
}
```

Do not enable managed hosting solely to preview the catalog on an existing
self-hosted instance. The setting also affects signup, billing and runtime
policy.

## First connected-app milestone

1. Evaluate one provider using a test project and synthetic data. Confirm
   commercial embedding and data-processing terms, supported regions, OAuth
   consent and per-action cost. Import only approved metadata; count distinct
   apps with working connection paths, not tools or alternative toolkit
   variants. Do not publish the target as achieved without this evidence.
2. Connect one read-only app action, such as listing files from a dedicated
   test account. Keep its credential with the connection provider or in the
   isolated data plane. The shared control plane tracks provisioning and plan
   metadata, never customer workflow payloads or OAuth tokens.
3. Bind execution to an explicit workspace, project, connection and allowed
   action, all checked on the server. Connect and disconnect are admin actions.
   An app's presence in the catalog never grants any of these permissions.
   Audit the actor, action and outcome without logging tokens or payloads.
4. Verify two isolated sandboxes. Workspace A can run the selected read action;
   B, self-hosted, disconnected and revoked cases cannot. Test expired
   consents, explicit account selection, provider limits and unavailable
   provider behavior. No implicit fallback to another account. Only then
   trial a write action with explicit human approval.

Pilot provisioning, billing, provider-backed OAuth and action execution are
separate milestones. This preview does not provision or modify them.
