#!/usr/bin/env bash
# Build source-free PlaceContext GitHub release assets.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VERSION=""
NATIVE_HOST=""
IMAGE=""
OUTPUT_DIR="$ROOT/dist/upload"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) VERSION="${2#v}"; shift 2 ;;
    --native-host) NATIVE_HOST="$2"; shift 2 ;;
    --image) IMAGE="$2"; shift 2 ;;
    --output) OUTPUT_DIR="$2"; shift 2 ;;
    -h|--help)
      printf '%s\n' \
        'Build a source-free PlaceContext release bundle.' \
        'Usage: package.sh [--version VERSION] --image IMAGE [--output DIR] [--native-host PUBLISHED_HOST_DIR]'
      exit 0 ;;
    *) printf 'Unknown option: %s\n' "$1" >&2; exit 2 ;;
  esac
done

if [[ -z "$VERSION" ]]; then
  VERSION="$(git -C "$ROOT" rev-parse --short=8 HEAD)"
fi
[[ "$VERSION" =~ ^[A-Za-z0-9._-]+$ ]] || { printf 'Invalid version: %s\n' "$VERSION" >&2; exit 2; }
[[ "$IMAGE" =~ ^ghcr\.io/[a-z0-9._/-]+(@sha256:[a-f0-9]{64}|:[A-Za-z0-9._-]+)$ ]] \
  || { printf 'Invalid or missing GHCR image: %s\n' "$IMAGE" >&2; exit 2; }

if [[ -n "$NATIVE_HOST" ]]; then
  [[ -f "$NATIVE_HOST/PlaceContext.Host.dll" && -f "$NATIVE_HOST/PlaceContext.Host.runtimeconfig.json" &&
     -d "$NATIVE_HOST/wwwroot" ]] || { printf 'Incomplete published native host\n' >&2; exit 2; }
fi

command -v go >/dev/null || { printf 'Go is required to build the CLI assets\n' >&2; exit 1; }
if command -v sha256sum >/dev/null; then
  CHECKSUM=(sha256sum)
elif command -v shasum >/dev/null; then
  CHECKSUM=(shasum -a 256)
else
  printf 'sha256sum or shasum is required\n' >&2
  exit 1
fi

TEMP="$(mktemp -d "${TMPDIR:-/tmp}/placecontext-package.XXXXXX")"
cleanup() { rm -rf "$TEMP"; }
trap cleanup EXIT

STAGE="$TEMP/placecontext-deploy"
mkdir -p "$STAGE"
cp -R "$ROOT/deploy/release/k3s" "$STAGE/k3s"
cp "$ROOT/deploy/release/install.sh" "$STAGE/install.sh"
cp "$ROOT/deploy/release/install-production.sh" "$STAGE/install-production.sh"
cp -R "$ROOT/deploy/release/pqc" "$STAGE/pqc"
cp "$ROOT/LICENSE" "$ROOT/NOTICE" "$ROOT/THIRD-PARTY-NOTICES.md" "$STAGE/"
cp "$ROOT/deploy/release/"internal-{data,http}-tls.md "$STAGE/"
printf '%s\n' "$VERSION" > "$STAGE/VERSION"
printf '%s\n' "$IMAGE" > "$STAGE/RUNTIME_IMAGE"
for target in linux/amd64 linux/arm64 darwin/amd64 darwin/arm64; do
  os="${target%/*}"
  arch="${target#*/}"
  mkdir -p "$STAGE/cli/$target"
  (
    cd "$ROOT/cli"
    GOWORK=off CGO_ENABLED=0 GOOS="$os" GOARCH="$arch" go build -mod=readonly -trimpath \
      -ldflags='-s -w' -o "$STAGE/cli/$target/placecontext" .
  )
done
chmod 0755 "$STAGE/install.sh"
chmod 0755 "$STAGE/install-production.sh"

RELEASE_DIR="$OUTPUT_DIR/releases/$VERSION"
ASSET="placecontext-deploy.tar.gz"
mkdir -p "$RELEASE_DIR" "$OUTPUT_DIR/latest"
tar -C "$TEMP" -czf "$RELEASE_DIR/$ASSET" placecontext-deploy
(
  cd "$RELEASE_DIR"
  "${CHECKSUM[@]}" "$ASSET" > SHA256SUMS
)
if [[ -n "$NATIVE_HOST" ]]; then
  NATIVE_STAGE="$TEMP/native/placecontext-deploy"
  mkdir -p "$NATIVE_STAGE/host" "$NATIVE_STAGE/cli"
  cp -R "$NATIVE_HOST/." "$NATIVE_STAGE/host/"
  cp -R "$STAGE/cli/linux" "$NATIVE_STAGE/cli/linux"
  cp "$ROOT/deploy/release/start-native.sh" "$NATIVE_STAGE/start.sh"
  chmod 0755 "$NATIVE_STAGE/start.sh"
  cp "$STAGE/LICENSE" "$STAGE/NOTICE" "$STAGE/THIRD-PARTY-NOTICES.md" "$STAGE/VERSION" "$NATIVE_STAGE/"
  native_asset="placecontext-native.tar.gz"
  tar -C "$TEMP/native" -czf "$RELEASE_DIR/$native_asset" placecontext-deploy
  (
    cd "$RELEASE_DIR"
    "${CHECKSUM[@]}" "$native_asset" >> SHA256SUMS
  )
  printf '==> Built %s\n' "$RELEASE_DIR/$native_asset"
fi
cp "$ROOT/deploy/release/install.sh" "$OUTPUT_DIR/install.sh"
cp "$ROOT/join.sh" "$OUTPUT_DIR/join.sh"
printf '%s\n' "$VERSION" > "$RELEASE_DIR/VERSION"
printf '%s\n' "$VERSION" > "$OUTPUT_DIR/latest/VERSION"

printf '==> Built %s\n' "$RELEASE_DIR/$ASSET"
printf '    Version: %s\n' "$VERSION"
printf '    Runtime: %s\n' "$IMAGE"
