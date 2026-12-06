# PlaceContext CLI

Use the CLI to capture a Git-reviewable project inventory and sync SDK-authored
job, workflow, queue and agent definitions from a repository. It can also
install the opt-in native host for local evaluation.

## Install

The public v0.1.23 bundle does not include this CLI or support `--cli-only`.
From a current source checkout, use Go 1.26 or newer to build and try the setup wizard:

```sh
cd cli
go build -o placecontext .
./placecontext setup
```

Use `./placecontext` for other commands below, or put the binary on your `PATH`.

Starting with v0.1.24, the PlaceContext installer can install just the CLI
on Linux and macOS (x86-64 and ARM64):

```sh
curl -fsSL https://get.placecontext.io/install.sh | bash -s -- --cli-only
export PATH="$HOME/.local/share/placecontext/bin:$PATH"
placecontext --help
```

If you use `--install-dir DIR`, add `DIR/bin` to your path instead. Re-running the
CLI-enabled installer updates the CLI. No Go or Python installation is required for this path.

Set `PLACECONTEXT_URL` to the deployment origin. For authenticated commands,
inject `PLACECONTEXT_API_KEY` through your local secret manager or protected CI
environment. The current management key has Owner privileges. Never commit it
or share it with an attached worker. Use HTTPS for deployments; plain HTTP is
allowed only on loopback. Put `--endpoint` before the subcommand to override
the environment's origin.

```sh
placecontext deployment status
placecontext project export --project "$PLACECONTEXT_PROJECT_ID" --output project.inventory.yaml
```

`deployment status` checks only the server's liveness probe. For cluster installation,
upgrades, or infrastructure change plans, use the
[deployment guide](../deploy/release/README.md) and [Terraform](../terraform/README.md).

### Install the native host from the CLI

On Linux x64 or ARM64, with a CLI and release that support native installation:

```sh
placecontext install --native --confirm
```

The command invokes the official verified-bundle installer and prints the
foreground launcher path. It does not start the server or provision
PostgreSQL. See the [native guide](../deploy/release/native-runtime.md) for the
database, runtime, and startup requirements. Use `--version vX.Y.Z` to pin a
native-capable release, `--install-dir DIR` to choose a location, and
`--port PORT` to choose a loopback port. Omit `--confirm` to prevent any
download or install. The cluster installation remains a separate path.

### Install interactively

Run `placecontext setup`. In a terminal, use arrow keys (or the option number)
and Enter; Ctrl+C cancels. The wizard reviews your answers and starts the
matching installer only after you choose **Yes**. It does not generate a plan
file. Use `--plain` for line-by-line prompts; pipes and redirects use that mode
automatically. Set `NO_COLOR=1` to disable colour.

| Mode | Database and prerequisites | What setup installs |
| --- | --- | --- |
| Local lab | Bundled PostgreSQL; the lab installer may require Docker or Linux sudo | Local k3d cluster, database and loopback portal |
| Native Linux | Your dedicated PostgreSQL and ASP.NET Core Runtime 10 | Host and CLI; set the database and Data Protection environment privately before starting the printed launcher |
| Production | Existing Kubernetes cluster, external PostgreSQL with verified TLS, TLS and object storage and the required secrets | PlaceContext resources in the selected Kubernetes context; requires a checksum-verified extracted release bundle |

Use `--version` and `--install-dir` for local or native installs. For production,
see the [production checklist](../deploy/release/README.md#production-on-kubernetes)
and pass `--release-bundle DIR` or enter the extracted bundle directory at
the prompt. Choose managed or self-operated PostgreSQL to describe what is
already configured; the production installer uses the existing
`placecontext-db` Kubernetes secret. Do not enter credentials in the wizard.

### Review a project in Git

Export calls the scoped
[definition inventory API](../docs/management-api.md#get-apiv1projectsiddefinition-inventory).
It requires a server with that endpoint. The YAML records project identity,
job IDs and execution flags, and workflow topology including routes and wait
durations. The server and CLI both allowlist those fields; they do not export
job code, environment values, input defaults, condition expressions, prompts,
connection credentials, run data, or timestamps. Review names and paths before
committing, especially to a public repo.

This is an inventory, **not a restorable project backup**. The CLI refuses to
apply it. Without `--output`, export writes to stdout; with `--output`, it only
creates a new file. Never use public Git to store credentials or sensitive
values, even in an authored SDK manifest.

### Sync SDK definitions

Pass an SDK code manifest as YAML (JSON is also valid). The fields are
`version`, `package`, `jobs`, and `workflows`, with optional `queues` (version 5+)
and `agents` (required in version 7). Step MCP allowlists require version 6+;
step `agentKey` references require version 7+. Nested workflows use version 8:
a named `subWorkflow` step's `childWorkflow` is a workflow key from the same
manifest, not a portal workflow ID. Children run automatically; put human or
external-agent waits in the parent. For example, generate a working
manifest from the existing Python orders example:

```sh
PYTHONPATH=sdks/python python3 - <<'PY' > orders.yaml
import json
import runpy

app = runpy.run_path("sdks/examples/orders.py")["app"]
print(json.dumps(app.manifest(), indent=2))
PY
placecontext code validate orders.yaml
placecontext code apply orders.yaml --project "$PLACECONTEXT_PROJECT_ID" --confirm
```

Use the version required by the SDK features and server. Validation checks the
local structure and nested dependencies, not deployment drift, all workflow
semantics, or worker availability. Apply uses the existing transactional code-sync API, with
`overwrite=false` on every call. Reapplying unchanged definitions is safe;
external edits produce a conflict. There is no server-side dry-run and the CLI
does not present local validation as one.

`placecontext jobs push jobs.yaml --project "$PLACECONTEXT_PROJECT_ID" --confirm`
uses the same API but requires a nonempty `jobs` list and no workflow, queue,
or agent definitions. Use `code apply` for the complete manifest.
These commands register definitions only. They do not start jobs, publish
packages, copy existing native jobs, or upload source code. Run a compatible SDK
worker separately for attached jobs. Native job creates and replacements do not
currently have the idempotency and revision checks needed for safe generic YAML
apply, so this CLI does not offer that operation.

## Verify locally

```sh
(cd cli && go test ./... && go build -o placecontext .)
python -m pip install PyYAML==6.0.3
PLACECONTEXT_TEST_EXECUTABLE="$PWD/cli/placecontext" python -m unittest discover -s cli/tests -v
```

The CLI tests use a loopback HTTP server and never contact a deployment.
