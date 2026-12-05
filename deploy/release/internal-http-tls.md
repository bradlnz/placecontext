# Verified TLS between ingress, workers, and the PlaceContext host

Separate from [data TLS](internal-data-tls.md) and the
[post-quantum edge](pqc/README.md), this required production profile makes Kestrel
accept only TLS 1.2 or TLS 1.3. A forwarded header cannot substitute for TLS.
Browser and SDK authentication do not change. This is verified server-side TLS,
not mutual TLS or post-quantum encryption.

## Kubernetes with Traefik

1. Confirm Traefik's Kubernetes CRD provider supports `ServersTransport` and
   can watch `placecontext`. Use the default Kubernetes cluster DNS suffix
   `cluster.local` with this overlay.
2. Issue an upstream host certificate with the DNS SAN
   `placecontext.placecontext.svc.cluster.local`. Put its PEM certificate and
   key in the `placecontext-upstream-tls` Kubernetes TLS secret. Put only its
   issuing CA chain in `placecontext-upstream-ca`, under `ca.crt`, in the
   `placecontext` namespace. Keep the separate public ingress certificate.
3. Ensure connecting SDK workers trust their endpoint's issuing CA and use an
   HTTPS origin. Workers reaching the Service directly must trust the
   upstream CA and use the Service DNS name. New managed queue clients receive
   the HTTPS Service URL under `PLACECONTEXT_API_URL`. Install the upstream CA
   in their app image's trust store as part of rollout. Existing managed apps
   with an HTTP URL must be updated or recreated: the HTTP Service port is
   removed, with no plaintext fallback. Existing worker credentials and queue
   scope do not change.
4. Run the packaged production installer with its existing arguments. The
   installer always renders the verified HTTPS overlay: no flag is needed
   and there is no production HTTP fallback. It also enables the
   [required data TLS policy](internal-data-tls.md). Use a staging cluster or
   a maintenance window: the deployment and Service change protocol, so the
   migration is not guaranteed to be interruption-free.

Both Ingress routes use HTTPS to the app and validate its certificate against
the supplied upstream CA and service DNS name. The public HTTP route still
redirects to HTTPS; the app does not serve an HTTP backend. Kubernetes health
probes use HTTPS but, by Kubernetes design, do not validate the certificate.
Network access for managed queue clients is limited to platform-labelled
service namespaces and queue-client pods; normal authentication still applies.

## Direct host or a same-host edge

Mount a PEM certificate and key readable by the host. Use
`PlaceContext__DeploymentProfile=production` for a manually deployed production
host. Configure
`Kestrel__Certificates__Default__Path` and
`Kestrel__Certificates__Default__KeyPath` to point to those files. Set
`ASPNETCORE_URLS` to the HTTPS binding; the native launcher uses an HTTPS
loopback binding when this option is enabled. Configure any reverse proxy to
use HTTPS upstream, with verification enabled, its trusted CA set, and a
server name matching the upstream certificate. The stock loopback Caddy
configuration uses HTTP; replace its upstream with a certificate-verified
HTTPS transport before enabling this host setting. The native evaluation
launcher remains loopback-only. For evaluation of the HTTPS listener without
enabling the full production profile, set
`PlaceContext__InternalHttpTls__Required=true` and configure the same PEM
files. Neither per-feature setting can disable production TLS.

After rollout, verify a browser action and a real SDK worker run. Confirm
that direct plaintext cannot reach the app and that a proxy or SDK worker
using an untrusted upstream certificate fails to connect. Unrelated hosted
application-to-database connections, arbitrary connectors, and worker-to-worker
traffic are not changed.

References: [Traefik ServersTransport](https://doc.traefik.io/traefik/v3.5/reference/routing-configuration/kubernetes/crd/http/serverstransport/),
[ASP.NET Core Kestrel endpoint certificates](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0).
