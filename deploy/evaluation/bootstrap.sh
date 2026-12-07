#!/usr/bin/env bash
# Shared bootstrap for the public single-VM evaluation templates.
set -euo pipefail
umask 077

readonly version=v0.1.26
readonly installer_url="https://github.com/bradlnz/placecontext/releases/download/$version/install.sh"
readonly installer_sha256=1bb4ed26987a05370eaa5beebbd5420deecaf577fb145698911c34419740633e
readonly install_dir=/opt/placecontext
readonly health_url=http://127.0.0.1:7700/healthz

die() {
	printf 'PlaceContext evaluation: %s\n' "$*" >&2
	exit 1
}

[[ ${EUID} == 0 ]] || die 'run this script as root on a dedicated evaluation VM'
[[ $(uname -m) == x86_64 ]] || die 'use an x86-64 evaluation VM'
. /etc/os-release
[[ ${ID:-} == ubuntu && ${VERSION_ID:-} == 24.04 ]] || die 'use Ubuntu 24.04 LTS'
install -d -m 0700 -- "$install_dir"
exec 9>"$install_dir/bootstrap.lock"
flock -n 9 || die 'another bootstrap is running'

wait_for_health() {
	local attempt
	for ((attempt=0; attempt<45; attempt++)); do
		if curl -fsS --max-time 3 "$health_url" >/dev/null; then return 0; fi
		sleep 2
	done
	return 1
}

if [[ -f "$install_dir/bootstrap-ready" ]]; then
	[[ $(< "$install_dir/bootstrap-ready") == "$version" ]] || die 'the VM was bootstrapped with a different release'
	systemctl start docker
	wait_for_health || die 'previous installation did not become healthy; check the installer and container logs'
	exit 0
fi

export DEBIAN_FRONTEND=noninteractive
apt-get -o Acquire::Retries=3 update
apt-get -o Acquire::Retries=3 install --yes ca-certificates curl docker.io openssl
systemctl enable --now docker
DOCKER_HOST=unix:///var/run/docker.sock docker info >/dev/null

scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
	--retry 5 --max-time 120 --output "$scratch/install.sh" "$installer_url"
printf '%s  %s\n' "$installer_sha256" "$scratch/install.sh" | sha256sum --check --status ||
	die 'the release installer did not match its pinned checksum'

# The local installer keeps the portal on loopback and verifies the release bundle.
bash "$scratch/install.sh" --version "$version" --install-dir "$install_dir" --port 7700
wait_for_health || die 'the installer finished but the portal did not pass its local health check'
printf '%s\n' "$version" >"$install_dir/bootstrap-ready"
printf 'PlaceContext %s is ready on http://127.0.0.1:7700 through an SSH tunnel.\n' "$version"
