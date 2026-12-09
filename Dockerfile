# syntax=docker/dockerfile:1
# QEMU images are x86-64, independently of the application host architecture.
FROM --platform=linux/amd64 rust:1.98-bookworm@sha256:93ce27a88655056a51dbdd8f5f2d7ddc071c7b0070fb288a37b5a285fc83971e AS qemu-agent
WORKDIR /agent
COPY src/PlaceContext.DesktopAgent/ ./
RUN cargo test --locked && \
    cargo rustc --locked --release --target x86_64-unknown-linux-gnu -- -C target-feature=+crt-static

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
ARG TARGETARCH
WORKDIR /src
COPY . .
COPY --from=qemu-agent /agent/target/x86_64-unknown-linux-gnu/release/pc-jev /src/dist/qemu-agent-build/x86_64-unknown-linux-gnu/release/pc-jev
RUN arch="$TARGETARCH"; [ "$arch" != amd64 ] || arch=x64; \
    dotnet restore src/PlaceContext.Host/PlaceContext.Host.csproj -a "$arch" && \
    dotnet publish src/PlaceContext.Host/PlaceContext.Host.csproj -c Release -o /app/host -a "$arch" --no-restore -p:QemuAgentPrebuilt=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
LABEL org.opencontainers.image.source="https://github.com/bradlnz/placecontext" \
      org.opencontainers.image.description="Self-hosted agentic workflow orchestration engine" \
      org.opencontainers.image.licenses="Apache-2.0"
# QEMU uses software emulation by default; prepared desktop images are supplied by the operator.
# Refresh installed runtime packages from Ubuntu security. Keep existing glibc and util-linux floors.
RUN apt-get update && \
    apt-get install -y --no-install-recommends libgssapi-krb5-2 qemu-system-x86 && \
    apt-get install -y --only-upgrade libc6 libc-bin bsdutils libblkid1 libmount1 libsmartcols1 libuuid1 mount util-linux libicu74 libzstd1 tar && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc6)" ge 2.39-0ubuntu8.13 && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc-bin)" ge 2.39-0ubuntu8.13 && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libmount1)" ge 2.39.3-9ubuntu6.7 && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libicu74)" ge 74.2-1ubuntu3.3 && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libzstd1)" ge 1.5.5+dfsg2-2ubuntu0.1 && \
    dpkg --compare-versions "$(dpkg-query -W -f='${Version}' tar)" ge 1.35+dfsg-3ubuntu0.5 && \
    rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app/host ./host/
COPY LICENSE NOTICE THIRD-PARTY-NOTICES.md /usr/share/doc/placecontext/
EXPOSE 7700
USER $APP_UID
ENTRYPOINT ["dotnet", "host/PlaceContext.Host.dll"]
