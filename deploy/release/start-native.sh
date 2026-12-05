#!/usr/bin/env bash
# Launch the single-host evaluation runtime in the foreground.
set -euo pipefail

die() { printf 'PlaceContext native: %s\n' "$*" >&2; exit 1; }

root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
command -v dotnet >/dev/null || die "install ASP.NET Core Runtime 10 and put dotnet on PATH"
runtimes="$(dotnet --list-runtimes)"
grep -Eq '^Microsoft\.AspNetCore\.App 10\.' <<<"$runtimes" || die "install ASP.NET Core Runtime 10"
: "${PlaceContext__ConnectionString:?Set PlaceContext__ConnectionString for the evaluation PostgreSQL database}"
: "${PlaceContext__DataProtection__Key:?Set PlaceContext__DataProtection__Key to a stable private passphrase}"

port="$(cat "$root/PORT")"
[[ "$port" =~ ^[1-9][0-9]{0,4}$ ]] && (( port >= 1024 && port <= 65535 )) || die "invalid installed port"

umask 077
export PlaceContext__Runtime__Mode=native
export PlaceContext__Bootstrap__SeedDemoData="${PlaceContext__Bootstrap__SeedDemoData:-false}"
export PlaceContext__Bootstrap__DefaultProjectPath="${PlaceContext__Bootstrap__DefaultProjectPath:-$root/../../state/native-workspace}"
mkdir -p -- "$PlaceContext__Bootstrap__DefaultProjectPath"
export ASPNETCORE_ENVIRONMENT=Production DOTNET_ENVIRONMENT=Production

scheme=http
profile="${PlaceContext__DeploymentProfile:-}"
require_https="${PlaceContext__InternalHttpTls__Required:-false}"
if [[ "${profile,,}" == production || "${require_https,,}" == true ]]; then
  scheme=https
fi
export ASPNETCORE_URLS="$scheme://127.0.0.1:$port"
cd "$root/host"
exec dotnet PlaceContext.Host.dll
