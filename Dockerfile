# syntax=docker/dockerfile:1
# Fleetdeck – multi-stage build: web (Node) → server + agenter + Mac-app (.NET 10) → lille runtime-billede

# ---- 1. Webgrænseflade (React + TypeScript + Vite)
# Web og .NET bygges på byggemaskinens egen arkitektur (hurtigt, også ved arm64-billeder): resultatet er arkitekturuafhængigt,
# og agenterne krydskompileres alligevel. Kun runtime-trinnet er pr. platform (linux/amd64, linux/arm64).
FROM --platform=$BUILDPLATFORM node:24-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build -- --outDir /out/wwwroot

# ---- 2. Server og agent (.NET 10 SDK)
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props Fleetdeck.slnx ./
COPY src/Fleetdeck.Shared/Fleetdeck.Shared.csproj src/Fleetdeck.Shared/
COPY src/Fleetdeck.Server/Fleetdeck.Server.csproj src/Fleetdeck.Server/
COPY src/Fleetdeck.Agent.Windows/Fleetdeck.Agent.Windows.csproj src/Fleetdeck.Agent.Windows/
COPY src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj src/Fleetdeck.Agent.Unix/
COPY src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj src/Fleetdeck.Desktop/
COPY src/Fleetdeck.MacApp/Fleetdeck.MacApp.csproj src/Fleetdeck.MacApp/
COPY src/Fleetdeck.MacPack/Fleetdeck.MacPack.csproj src/Fleetdeck.MacPack/
RUN dotnet restore src/Fleetdeck.Server/Fleetdeck.Server.csproj \
 && dotnet restore src/Fleetdeck.Agent.Windows/Fleetdeck.Agent.Windows.csproj -p:EnableWindowsTargeting=true \
 && dotnet restore src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj
COPY src/ src/
RUN dotnet publish src/Fleetdeck.Server/Fleetdeck.Server.csproj -c Release -o /out/server --no-restore
# Windows-agenten krydskompileres på Linux til én selvstændig .exe
RUN dotnet publish src/Fleetdeck.Agent.Windows/Fleetdeck.Agent.Windows.csproj -c Release -o /out/agent -p:EnableWindowsTargeting=true --no-restore
# Linux-agenten (x64, ARM64, 32-bit ARM, musl til Alpine) og Mac-agenten (Apple Silicon og Intel) – hver som én fil
RUN dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -o /out/linuxagent --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r linux-arm64 -o /out/linuxagent-arm64 --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r linux-arm -o /out/linuxagent-arm --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r linux-musl-x64 -o /out/linuxagent-musl-x64 --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r linux-musl-arm64 -o /out/linuxagent-musl-arm64 --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r osx-arm64 -o /out/macagent-arm64 --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r osx-x64 -o /out/macagent-x64 --no-restore \
 && dotnet publish src/Fleetdeck.Agent.Unix/Fleetdeck.Agent.Unix.csproj -c Release -r osx-x64 -p:FleetdeckLegacy=true -o /out/macagent-x64-legacy
# ↑ legacy: Intel-Mac'er med macOS 10.15–11 (.NET 8, egne obj-legacy-mapper; se Directory.Build.props og Shared/MacCompat.cs)
# Desktop-appen (Fleetdeck.Desktop, 100 % C#/Avalonia 12) krydskompileret til Windows, Linux og macOS.
# På macOS pakkes Fleetdeck.app, ad hoc-signeres og laves som DMG (HFS+ + UDZO) af src/Fleetdeck.MacPack i ren .NET –
# uden Xcode, hdiutil, Swift-runner eller libdmg. Avalonia ejer selv macOS-menulinjen (ingen Contents/Resources/menu/).
RUN V=$(dotnet msbuild src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -getProperty:Version) \
 && dotnet publish src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -c Release -r win-x64 -p:EnableWindowsTargeting=true -p:PublishSingleFile=true -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/desktop-win-x64 \
 && dotnet publish src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -c Release -r linux-x64 -p:PublishSingleFile=true -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/desktop-linux-x64 \
 && dotnet publish src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -c Release -r linux-arm64 -p:PublishSingleFile=true -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/desktop-linux-arm64 \
 && dotnet publish src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -c Release -r osx-arm64 -p:PublishSingleFile=true -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/desktop-osx-arm64 \
 && dotnet publish src/Fleetdeck.Desktop/Fleetdeck.Desktop.csproj -c Release -r osx-x64 -p:PublishSingleFile=true -p:SelfContained=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out/desktop-osx-x64 \
 && dotnet publish src/Fleetdeck.MacApp/Fleetdeck.MacApp.csproj -c Release -r osx-x64 -p:FleetdeckLegacy=true -o /out/macapp-x64-legacy \
 && mkdir -p /out/desktop /out/dmg /out/macpack-arm64 /out/macpack-x64 \
 && cp /out/desktop-win-x64/Fleetdeck.Desktop.exe /out/desktop/Fleetdeck.Desktop.exe \
 && cp /out/desktop-linux-x64/Fleetdeck.Desktop /out/desktop/fleetdeck-desktop \
 && cp /out/desktop-linux-arm64/Fleetdeck.Desktop /out/desktop/fleetdeck-desktop-arm64 \
 && cp /out/desktop-osx-arm64/Fleetdeck.Desktop /out/macpack-arm64/Fleetdeck \
 && cp /out/desktop-osx-x64/Fleetdeck.Desktop /out/macpack-x64/Fleetdeck \
 && dotnet build src/Fleetdeck.MacPack/Fleetdeck.MacPack.csproj -c Release -o /out/macpack \
 && dotnet /out/macpack/fleetdeck-macpack.dll all --publish /out/macpack-arm64 --version "$V" --icon src/Fleetdeck.Agent.Windows/fleetdeck.ico --out /out/dmg/Fleetdeck-mac-arm64.dmg \
 && dotnet /out/macpack/fleetdeck-macpack.dll all --publish /out/macpack-x64 --version "$V" --icon src/Fleetdeck.Agent.Windows/fleetdeck.ico --out /out/dmg/Fleetdeck-mac-x64.dmg \
 && dotnet /out/macpack/fleetdeck-macpack.dll all --publish /out/macapp-x64-legacy --version "$V" --icon src/Fleetdeck.Agent.Windows/fleetdeck.ico --out /out/dmg/Fleetdeck-mac-x64-legacy.dmg
# ↑ legacy-DMG'en (.NET 8 til macOS 10.15–11) og moderne DMG'er pakkes alle uden Swift-menu

# ---- cloudflared (Offentlig adgang kørt i selve Fleetdeck): fast version, tjekket mod Cloudflares offentliggjorte SHA-256
FROM alpine:3.22 AS cloudflared
ARG TARGETARCH
ARG CLOUDFLARED_VERSION=2026.11.1
RUN apk add --no-cache curl \
 && A="${TARGETARCH:-amd64}" \
 && case "$A" in amd64) S=97bb3b02d23a5980fc9c15a1a270e692da1923f103f920d5b16d4931d5ab55e7 ;; arm64) S=b155cec3e48e489cfb8e5c602769fb8c771083018d8881d68b4d18a791567c5a ;; *) echo "ukendt arkitektur $A" >&2; exit 1 ;; esac \
 && curl -fsSL -o /cloudflared "https://github.com/cloudflare/cloudflared/releases/download/$CLOUDFLARED_VERSION/cloudflared-linux-$A" \
 && echo "$S  /cloudflared" | sha256sum -c - \
 && chmod 755 /cloudflared

# ---- tailscale (Indbygget HTTPS-fjernadgang i Fleetdeck): fast version, SHA-256-verificeret
FROM alpine:3.22 AS tailscale
ARG TARGETARCH
ARG TAILSCALE_VERSION=1.106.4
RUN apk add --no-cache curl tar \
 && A="${TARGETARCH:-amd64}" \
 && case "$A" in amd64) S=b2ed0c7b6109669d690ceef57e9112a0fc24f45c5cafacdc2ae999a91d1050f1 ;; arm64) S=60f9338104b1fef6cb1a9bfc2343ada46af245f31ec725851df267b8fa4d987d ;; *) echo "ukendt arkitektur $A" >&2; exit 1 ;; esac \
 && curl -fsSL -o /ts.tgz "https://pkgs.tailscale.com/stable/tailscale_${TAILSCALE_VERSION}_${A}.tgz" \
 && echo "$S  /ts.tgz" | sha256sum -c - \
 && mkdir -p /out \
 && tar -xzf /ts.tgz --strip-components=1 -C /out "tailscale_${TAILSCALE_VERSION}_${A}/tailscale" "tailscale_${TAILSCALE_VERSION}_${A}/tailscaled" \
 && chmod 755 /out/tailscale /out/tailscaled

# ---- 3. Runtime (+ dnsmasq til netværksboot: proxy-DHCP og TFTP)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update  && apt-get install -y --no-install-recommends dnsmasq-base iproute2 fdisk mtools xz-utils  && rm -rf /var/lib/apt/lists/*
ENV DATA_DIR=/data WINSETUP_DIR=/winsetup AGENT_DIR=/app/agent PORT=8585 TZ=Europe/Copenhagen \
    ASPNETCORE_ENVIRONMENT=Production DOTNET_gcServer=0
WORKDIR /app
COPY --from=build /out/server ./
COPY --from=web /out/wwwroot ./wwwroot
COPY --from=build /out/agent/Fleetdeck.exe ./agent/Fleetdeck.exe
COPY --from=build /out/linuxagent/fleetdeck-agent ./agent/fleetdeck-agent
COPY --from=build /out/linuxagent-arm64/fleetdeck-agent ./agent/fleetdeck-agent-arm64
COPY --from=build /out/linuxagent-arm/fleetdeck-agent ./agent/fleetdeck-agent-arm
COPY --from=build /out/linuxagent-musl-x64/fleetdeck-agent ./agent/fleetdeck-agent-musl-x64
COPY --from=build /out/linuxagent-musl-arm64/fleetdeck-agent ./agent/fleetdeck-agent-musl-arm64
COPY --from=build /out/macagent-arm64/fleetdeck-agent ./agent/fleetdeck-agent-mac-arm64
COPY --from=build /out/macagent-x64/fleetdeck-agent ./agent/fleetdeck-agent-mac-x64
COPY --from=build /out/macagent-x64-legacy/fleetdeck-agent ./agent/fleetdeck-agent-mac-x64-legacy
COPY --from=build /out/desktop/ ./agent/
COPY --from=build /out/dmg/ ./agent/
COPY deploy/docker/dnsmasq.conf /app/pxe/dnsmasq.conf
COPY --from=cloudflared /cloudflared /usr/local/bin/cloudflared
COPY --from=tailscale /out/tailscale /out/tailscaled /usr/local/bin/
COPY --chmod=755 deploy/docker/start.sh /app/start.sh
VOLUME ["/data", "/winsetup"]
EXPOSE 8585 67/udp 69/udp 4011/udp
HEALTHCHECK --interval=60s --timeout=5s --start-period=30s CMD ["dotnet", "Fleetdeck.Server.dll", "--healthcheck"]
ENTRYPOINT ["/app/start.sh"]
