# Native evaluation on Linux

Native mode runs the portal, built-in workflow steps such as Query Data and
approval, and connected SDK workers without Docker, Kubernetes or a kubeconfig.
It is an opt-in, single-host evaluation mode. The default installer still runs
the cluster version.

## Install and start

1. On Linux (x64 or ARM64), install the current ASP.NET Core Runtime
   10 patch, Bash, curl, tar and a SHA-256 checksum tool. Provide a dedicated
   PostgreSQL database on an evaluation instance. To provision internal project
   SQL logins, the platform connection must use a password-authenticated
   PostgreSQL superuser on that instance, and PostgreSQL must allow password
   authentication for generated project logins. See the
   [project-role security requirements](../../SECURITY.md). Do not use a shared
   production instance for evaluation.
2. For a release that lists `placecontext-native.tar.gz` among its assets, run:

   ```bash
   curl -fsSL https://get.placecontext.io/install.sh | bash -s -- --native
   ```

   With a CLI that supports native installs, the equivalent command is
   `placecontext install --native --confirm`. In a CLI with guided
   installation support, run `placecontext setup`, choose Native, and confirm
   to install the host and CLI. Set the PostgreSQL connection and Data Protection
   key privately before running the launcher.

   The installer verifies the release checksum and installs without root privileges.
   Use `--port` to choose a different unprivileged local port or
   `--version vX.Y.Z` to pin a release. v0.1.24 does not include this asset.
3. Set these environment variables privately in the shell used to start it:

   | Variable | Value |
   | --- | --- |
   | `PlaceContext__ConnectionString` | Dedicated PostgreSQL connection string |
   | `PlaceContext__DataProtection__Key` | A strong private passphrase; keep the same value across restarts and upgrades of this database |
   | `PlaceContext__OAuth__SigningKeyPem` | Optional private RSA key; keep it stable if OAuth access tokens must survive restarts |

   Run the `start.sh` path printed by the installer. It runs in the foreground
   and binds to `http://127.0.0.1:7700` by default. The CLI is at
   `bin/placecontext` inside the same version directory. The installer does not
   start a service, store credentials, or change a cluster installation.
4. Open the portal, create the first workspace, and connect a model under
   **Settings → Models** to use Ask Workflow. No model is bundled.

SDK job code runs in the connected application, not in the PlaceContext host.
Container, Docker build/run and QEMU jobs, cluster application queues, and
managed service/database provisioning are unavailable. Native mode never falls
back to running isolated job code as a local process. Configure a separate
artifact store for file retention if needed. Start with a dedicated database;
there is no automatic migration from a cluster.

## Run from source

Publish with `dotnet publish src/PlaceContext.Host -c Release -p:SkipQemuGuestAgent=true -o .local/native/host`.
Set the database and Data Protection variables above, then set
`PlaceContext__Runtime__Mode=native` and run
`dotnet PlaceContext.Host.dll --urls http://127.0.0.1:7700` from the published
`host` directory. To bootstrap a workspace as a non-root user, set
`PlaceContext__Bootstrap__DefaultProjectPath` to a directory you can write to.
