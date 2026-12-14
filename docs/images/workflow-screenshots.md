# Workflow screenshot provenance

## Cloud preview stills — 13 December 2026

Unedited Chromium screenshots of the running local Cloud-mode app built at
[`c6e416b`](https://github.com/bradlnz/placecontext/commit/c6e416b8f4dcd6d992dbaea8b56c6656c2b6e36d),
using fictional SiteWatch monitoring data. These are source-build previews,
not captures of a deployed Cloud instance or the public v0.1.26 package.

| Image | What it shows |
| --- | --- |
| [Cloud dashboard](cloud-site-monitoring-dashboard.png) | Activity and approval cards alongside counts, gauges and monitoring charts. Run states were seeded for the preview. |
| [SiteWatch analytics](cloud-site-monitoring-analytics.png) | An alert heatmap and charts backed by queries over the sample monitoring data. |
| [Human review](cloud-workflow-review.png) | A seeded critical pump alert awaiting a human decision, with its evidence beside the canvas. No response was submitted. |

All three screenshots are 1440 × 1080. The Agents still and order-workflow
recording are from separate captures.

## Agents and earlier monitoring stills — 7 December 2026

Captured from the local running Blazor app in dark mode with the transparent plot
background fix. These are direct browser screenshots, with no generated UI,
substituted values, or changed execution statuses.

| Image | What it shows |
| --- | --- |
| [Monitoring dashboard](site-monitoring-dashboard.png) | SiteWatch's saved dashboard: counts, gauges, energy usage, and fleet state. The current layout has 19 visible widgets. |
| [Analytics](site-monitoring-analytics.png) | The same project's 20 saved SQL charts, including temperature, alerts, energy, and water. |
| [Agents](agents-workspace.png) | The existing master agent's configuration canvas and editable YAML, opened from the separate Agents section. No settings were saved. |
| [Completed run](workflow-run-current.png) | The existing successful `SDK order approval (.NET)` run `7e94d90b-eddf-4e63-958d-26c09aa2d665`, executed on 30 November 2026. No workflow was started or approved for this capture. |

SiteWatch uses 549,588 synthetic records across 12 sites and 240 assets; it does
not poll real sensors. Its project ID is `ad64bcb2-2dfe-5604-b6e7-0772ca472a54`.
The agent and run captures use the `SDK examples` project,
`a0fe33c2-e706-468f-ba48-3b07dca8ff93`.
Monitoring images are 1920 × 1320; the agent and run workspaces are 1600 × 1000.
The capture checked transparent plot backgrounds in both light and dark modes,
waited for real SVG charts, and found no chart query or browser script errors.
The README videos and GIFs remain earlier recordings.

## Earlier workflow captures — 11 November 2026

Recaptured in dark mode on 11 November 2026 (Australia/Brisbane) from the running PlaceContext
Blazor application at source revision
[`bd3d870`](https://github.com/bradlnz/placecontext/commit/bd3d870699ec11d2e94590bb4b034e45b8f1bfb5).
The Host Release build completed with zero warnings and zero errors.

The captures use a local PostgreSQL 16 database and sample company records. Screens are browser
captures of the actual application; no mock pages, generated
UI imagery, or substituted run statuses were used.

| Image | What it shows |
| --- | --- |
| [Query data](workflow-query-data.png) | The first step's Monaco SQL editor with syntax highlighting, table columns, a three-row preview, and the output passed to the agent. |
| [Decision flow](workflow-decision-flow.png) | The complete five-stage canvas, starting with Query data, then agent review, human approval, and the two conditional query stages. |
| [Human approval](workflow-human-approval.png) | A real run paused after the query and external-agent task completed. |
| [Completed run](workflow-run-completed.png) | The approved run: the handoff query succeeded and the follow-up query was skipped. |

## Execution checks

Two runs were completed through the real workflow engine and the portal's response controls:

- **Yes:** `approved` was true; `handoff.row_count` was 2; no `held_accounts` output was produced.
- **No:** `approved` was false; `held_accounts.row_count` was 3; no `handoff` output was produced.
- Both runs read three input rows, finished with Succeeded status, and recorded the unselected query
  as Skipped. Query results were not truncated.
- A fresh Yes run was completed for the dark-mode approval and completed-run captures, with the
  same three input rows and two handoff rows.

## Render checks

- Switched to dark mode using the portal's theme control and verified the shell's theme attribute.
- Waited for Monaco's SQL model and editor to mount, then for at least three distinct computed token
  colours in the rendered SQL. The query screenshot shows Monaco, not its plain-text fallback.
- Waited for the real SQL preview to return the three sample accounts before capture.
- Captured the complete canvas at 2160 × 760 with horizontal scroll at zero and no horizontal overflow,
  keeping the initial query and both decision stages visible.
- Waited for the completed run's JSON model to contain the handoff output and verified its row count.
  Inspected every final image for layout and styling.

The capture browser served the application's pinned Monaco 0.52.2 assets from the unmodified npm
package through a local request cache because CDN access was unavailable in that browser environment.
The application code, Monaco assets, SQL results, and UI styling were not modified for the captures.

The agent step used External agent mode. A reviewer response based on the displayed query results
was supplied through the handoff form; no automatic model service was used for these captures.
The approval responses are demonstration inputs. No customer messages, CRM changes, container jobs,
or virtual machines were executed. Kubernetes workers and QEMU were not needed for the captured steps.
