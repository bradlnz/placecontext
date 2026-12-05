# Verified TLS for internal data connections

Set `PlaceContext__InternalDataTls__Required=true` to opt in on the host
and on each replica or process that runs the host. Set it as part of the
deployment configuration after preparing the upstream TLS endpoints. This
profile does not issue certificates, provision TLS services, or change the
default cluster and native installations.

| Connection | Required with the profile enabled |
| --- | --- |
| Platform PostgreSQL, including managed project schemas | TCP to a host named in the server certificate. Set `SSL Mode=VerifyFull;GSS Encryption Mode=Disable` in `PlaceContext__ConnectionString`. Trust the issuing CA through the system store or use `Root Certificate` with a mounted CA file. |
| Per-project external PostgreSQL | Hostname verification is the default for projects without an explicit mode. An explicitly weaker `PROJECT_DB_SSL_MODE` is rejected. Use `verify-full` and a CA the host trusts (system trust store or `PGSSLROOTCERT`). |
| Redis, when configured | Use the TLS endpoint with `ssl=true` in `PlaceContext__Redis__ConnectionString`; ensure the host trusts its CA and the certificate matches the server. |
| S3-compatible artifact storage, when configured | Configure a certificate-valid HTTPS endpoint under `PlaceContext__ObjectStore__Endpoint`. HTTPS is enforced on requests and retries, and the host's presigned PUT client does not follow redirects. Use the correct regional endpoint. |

The host refuses to start with a weak platform database, Redis or artifact
endpoint setting. External project settings are checked when the project
connects. The PostgreSQL and HTTPS clients perform actual certificate
validation at connection time; a valid-looking configuration is not proof
that a certificate is trusted. Do not disable verification to work around
certificate expiry or a hostname mismatch. For PostgreSQL details, see
[Npgsql's security and encryption guide](https://www.npgsql.org/doc/security.html).

The workload dependency cache is disabled in strict mode until its pod-side
downloader can enforce the same redirect policy. Jobs use their normal cold
dependency setup instead. This feature does not change application or
customer-supplied outbound traffic.

## Before using the profile in production

1. Provision server certificates, including the DNS names the clients
   actually use. Install the issuing CA in the clients' trust stores.
2. Stage the PostgreSQL secret, Redis TLS endpoint, and artifact HTTPS
   endpoint. Make the PostgreSQL server refuse plaintext on its named network
   endpoint where the operator controls it.
3. Enable the profile in an isolated environment first. Check startup,
   project queries, an SDK run and artifact reads and writes. Check that
   the database rejects an incorrect hostname or untrusted certificate.
4. Enable on all replicas only after those checks. Keep the existing cluster
   policies and identity checks in place; TLS does not replace authorization.

This profile does **not** secure the ingress-to-host hop, worker HTTP traffic,
cluster-managed application service connections, or arbitrary job and data
source connectors. For Kubernetes ingress and worker endpoints, use a
separate verified TLS or mTLS deployment configuration. This is standard
certificate-verified TLS, not a post-quantum transport policy.
