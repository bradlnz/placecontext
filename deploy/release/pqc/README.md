# Post-quantum cryptography (opt-in)

These are two independent protections. Enabling one does not enable the other.

## Vault

The vault already encrypts secrets symmetrically. The optional `pcvault2.` format
adds an ML-KEM-768 envelope with HKDF-SHA-256 and AES-256-GCM around a separate,
purpose-bound ASP.NET Data Protection payload. Decryption requires the ML-KEM
private key and the Data Protection key ring. This is not a replacement for
securing either key, host memory, backups, or the running application.

1. Confirm every replica has native .NET ML-KEM support. On Linux this requires
   OpenSSL 3.5 or newer in the **running image**; checking the host is not enough.
   Do not enable it on an unverified stock image.
2. Generate an 64-byte ML-KEM-768 private seed in a protected directory with
   OpenSSL 3.5+: `(umask 077; openssl rand -out vault-pqc.seed 64)`.
   Provision it through a secret manager and mount it read-only on each
   replica. Keep a recoverable encrypted backup separate from the database and
   Data Protection key material. Never commit it or put the key bytes in env vars.
3. Set `PlaceContext__Vault__Pqc__PrivateKeyPath` to the absolute mounted path.
   Leave `PlaceContext__Vault__Pqc__WriteEnabled=false` during rollout. Check
   all replicas can restart and read existing `pcenc1.` vault records before enabling writes.
   Unrecognized or plaintext records are rejected while the key is configured. Missing, unsupported or
   invalid key configuration fails startup when configured.
4. Set `PlaceContext__Vault__Pqc__WriteEnabled=true` and restart the replicas.
   New writes use the envelope. Existing secrets remain readable in their
   original format; there is no bulk rewrite. Re-save deliberately if needed.
   Turning writes off does **not** remove the need for the private key. Do not
   replace it or downgrade to a binary without this reader while any envelope
   or backup still needs the key. There is no automated key rotation in this
   version.

## Inbound traffic

The bundled Caddyfile is an opt-in **same-host edge** for a loopback-only
PlaceContext process on port 7700. It requires TLS 1.3 and the hybrid
`X25519MLKEM768` key exchange, with no classical-only option. Run a Caddy
build that supports `x25519mlkem768`. Provide:

- `PLACECONTEXT_PQC_SITE`: explicit HTTPS site address on the desired DNS name.
- `PLACECONTEXT_PQC_CERT` and `PLACECONTEXT_PQC_KEY`: paths to the existing
  trusted certificate and private key.

Set `PlaceContext__PublicBaseUrl` to that HTTPS site and
`ASPNETCORE_URLS=http://127.0.0.1:7700`. Ensure there is no parallel public HTTP
or HTTPS path to the same backend. Validate the Caddyfile before exposing the service. From a
client on the public side, run `./check-tls.sh your.dns.name` with OpenSSL 3.5+.
The probe verifies the certificate and hostname, demands the negotiated group,
and checks that TLS 1.3 with only X25519 and TLS 1.2 are rejected.

This protects browser and SDK traffic **up to that edge**. It does not replace
the Kubernetes Traefik deployment, configure a CDN, change certificates to
post-quantum signatures, or make separate PostgreSQL, S3, upstream SaaS, and
worker-to-worker connections post-quantum. Keep those routes independently
protected and verify each hop before making any end-to-end claim. Older clients
that lack the required group cannot connect to the strict edge.

References: [NIST FIPS 203](https://csrc.nist.gov/pubs/fips/203/final),
[.NET cryptography support](https://learn.microsoft.com/dotnet/standard/security/cross-platform-cryptography),
[Caddy TLS settings](https://caddyserver.com/docs/caddyfile/directives/tls).
