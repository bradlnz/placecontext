# PlaceContext CLI

Use the CLI to capture a Git-reviewable project inventory and sync SDK-authored
job, workflow, queue and agent definitions from a repository. It does not install or upgrade
the server.

## Install from this repository

Python 3.10 or newer:

```sh
pipx install ./cli
placecontext --help
```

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

`deployment status` checks only the server's liveness probe. For installation,
upgrades, or infrastructure change plans, use the
[deployment guide](../deploy/release/README.md) and [Terraform](../terraform/README.md).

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
step `agentKey` references require version 7. For example, generate a working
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
local structure, not deployment drift, workflow semantics, or worker
availability. Apply uses the existing transactional code-sync API, with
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
python -m pip install ./cli
python -m unittest discover -s cli/tests -v
```

The CLI tests use a loopback HTTP server and never contact a deployment.
