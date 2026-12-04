#!/usr/bin/env bash
# Check the public endpoint, not a backend service or an unverified certificate.
set -euo pipefail

if [[ $# -lt 1 || $# -gt 2 || ! "$1" =~ ^[A-Za-z0-9][A-Za-z0-9.-]*$ ]]; then
	printf 'Usage: %s DNS_HOST [PORT]\n' "$0" >&2
	exit 2
fi

host="$1"
port="${2:-443}"
if [[ ! "$port" =~ ^[1-9][0-9]{0,4}$ ]] || (( port > 65535 )); then
	printf 'Invalid TCP port.\n' >&2
	exit 2
fi

for command in openssl timeout; do
	command -v "$command" >/dev/null || { printf '%s is required.\n' "$command" >&2; exit 2; }
done
tls=(openssl s_client -connect "$host:$port" -servername "$host" -verify_hostname "$host" -verify_return_error -brief)

if ! hybrid="$(timeout 10 "${tls[@]}" -tls1_3 -groups X25519MLKEM768 </dev/null 2>&1)"; then
	printf 'Verified hybrid TLS handshake failed for %s:%s.\n%s\n' "$host" "$port" "$hybrid" >&2
	exit 1
fi
if ! grep -Eq '(Negotiated TLS1\.3 group|Peer Temp Key|Server Temp Key):[[:space:]]*X25519MLKEM768([,[:space:]]|$)' <<<"$hybrid"; then
	printf 'OpenSSL did not report the expected hybrid group.\n' >&2
	exit 1
fi
for version in -tls1_3 -tls1_2; do
	if classic="$(timeout 10 "${tls[@]}" "$version" -groups X25519 </dev/null 2>&1)"; then
		printf 'Classical-only handshake was accepted (%s).\n' "$version" >&2
		exit 1
	fi
	if ! grep -Eqi 'alert (handshake failure|protocol version|illegal parameter)|no shared (group|cipher)' <<<"$classic"; then
		printf 'Could not verify rejection of classical-only TLS (%s).\n%s\n' "$version" "$classic" >&2
		exit 1
	fi
done

printf '%s:%s negotiated X25519MLKEM768 and rejected classical-only TLS.\n' "$host" "$port"
