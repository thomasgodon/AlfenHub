# syntax=docker/dockerfile:1

# --- Build stage ---
# Runs on the machine that builds (BUILDPLATFORM) and cross-compiles for the image's platform
# (TARGETARCH: amd64 or arm64), so a multi-platform build needs no emulation.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# Restore as a separate layer for better caching.
# Copy every project file first so restoring the host transitively restores the layer projects.
COPY Directory.Build.props ./
COPY AlfenHub/AlfenHub.csproj AlfenHub/
COPY AlfenHub.Application/AlfenHub.Application.csproj AlfenHub.Application/
COPY AlfenHub.Domain/AlfenHub.Domain.csproj AlfenHub.Domain/
COPY AlfenHub.Infrastructure/AlfenHub.Infrastructure.csproj AlfenHub.Infrastructure/
RUN dotnet restore AlfenHub/AlfenHub.csproj -a $TARGETARCH

# The version the hub reports (dashboard, and `o.sw` in Home Assistant discovery). The workflow
# passes the release tag, or 0.0.0-unstable.g<commit>; a plain `docker build` gets 0.0.0-dev.
# Declared here, after the restore, so a new version does not throw away the restore layer.
ARG VERSION=0.0.0-dev

# Copy the rest and publish (framework-dependent; runtime comes from the base image)
COPY . .
RUN dotnet publish AlfenHub/AlfenHub.csproj -c Release -a $TARGETARCH --no-restore --self-contained false \
    "-p:Version=${VERSION}" -o /app/publish

# --- Runtime stage ---
# Hosts the read-only web dashboard (Kestrel) alongside the polling worker, so use the ASP.NET
# Core runtime image (the plain runtime image lacks the ASP.NET shared framework).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV DOTNET_ENVIRONMENT=Production

# Clear the base image's default ASPNETCORE_HTTP_PORTS=8080. The app binds Kestrel explicitly to
# DashboardOptions.Port (see Program.cs), so leaving this set only produces a misleading
# "Overriding HTTP_PORTS" warning on startup.
ENV ASPNETCORE_HTTP_PORTS=

# Read-only dashboard port. This documents the DEFAULT (DashboardOptions.Port = 8080); EXPOSE is
# informational only. If you change DashboardOptions__Port, change this and the published `-p`
# mapping to match, or the dashboard won't be reachable. Set DashboardOptions__Enabled=false to run
# as a plain worker with no listening port.
EXPOSE 8080

# Override config at `docker run` time via env vars using .NET's `__` section separator, e.g.:
#   -e AlfenModbusOptions__Host=charger.example.lan
#   -e KnxOptions__Host=knx.example.lan
#   -e MqttOptions__Host=mqtt.example.com
#   -e DashboardOptions__Port=8080
# Healthy = the hub answers on its dashboard port and its own loops still move; a device or a broker
# that is offline does not count. With the dashboard switched off there is nothing to ask and the
# check always passes. The short start interval lets a reverse proxy that waits for "healthy"
# (Traefik) route to a new container within seconds.
HEALTHCHECK --interval=30s --timeout=10s --retries=3 --start-period=30s --start-interval=2s \
    CMD ["dotnet", "AlfenHub.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "AlfenHub.dll"]
