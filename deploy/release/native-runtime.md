# Native runtime preview

Native mode runs the PlaceContext portal, workflow engine, project queries, and
connected SDK workers without Docker, Kubernetes, or a kubeconfig. It is a
single-host evaluation mode, not a replacement for the production cluster
deployment. The existing installer still uses the cluster runtime.

1. Provide a dedicated PostgreSQL database and its connection string. Use the
   same shared Data Protection passphrase requirements as the cluster host.
2. Publish the Host with the repository's .NET SDK:
   `dotnet publish src/PlaceContext.Host -c Release -p:SkipQemuGuestAgent=true -o .local/native/host`.
3. Set `PlaceContext__Runtime__Mode=native`, `PlaceContext__ConnectionString`,
   `PlaceContext__DataProtection__Key`, and
   `ASPNETCORE_URLS=http://127.0.0.1:7700` in the host environment. Run
   `dotnet PlaceContext.Host.dll` from the published `host` directory.
4. Open `http://localhost:7700`, create a workspace, and connect a model to
   use Ask Workflow. A model server is not included.

SDK job code runs inside the connected application, never in the PlaceContext
process. Cluster workload jobs, Docker build/run steps, QEMU steps, cluster
application queues, and managed service/database provisioning are not available
in native mode. Native mode does not fall back to executing untrusted job code on
the host. An external artifact store is still needed for file retention. There
is no automatic migration from a cluster and no production support implied.
