#
#
# Run the docker build command from src, not from the project directory
#
#


#
#
# Build stage
#
#
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy source
COPY . .

# Restore dependencies
RUN dotnet restore "Switchboard.Server/Switchboard.Server.csproj"

# Build the application
WORKDIR /src/Switchboard.Server
RUN dotnet build "Switchboard.Server.csproj" -c Release -f net10.0 -o /app/build /p:GeneratePackageOnBuild=false


#
#
# Publish stage
#
#
FROM build AS publish
RUN dotnet publish "Switchboard.Server.csproj" -c Release -f net10.0 -o /app/publish /p:UseAppHost=false /p:GeneratePackageOnBuild=false /p:ErrorOnDuplicatePublishOutputFiles=false


#
#
# Runtime stage
#
#
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS final

# Install network troubleshooting tools and useful utilities
RUN apt-get update && apt-get install -y --no-install-recommends \
    curl \
    wget \
    dnsutils \
    iputils-ping \
    net-tools \
    iproute2 \
    telnet \
    vim \
    jq \
    openssl \
    ca-certificates \
    && rm -rf /var/lib/apt/lists/*

# libmsquic, from Microsoft's package repository: .NET needs it for QUIC, so HTTP/3 works to clients
# (Webserver.Protocols.EnableHttp3) and to origins (Connection.Protocol Http3).
RUN curl -fsSL -o /tmp/packages-microsoft-prod.deb "https://packages.microsoft.com/config/ubuntu/$(. /etc/os-release && echo $VERSION_ID)/packages-microsoft-prod.deb" \
    && dpkg -i /tmp/packages-microsoft-prod.deb \
    && rm /tmp/packages-microsoft-prod.deb \
    && apt-get update && apt-get install -y --no-install-recommends libmsquic \
    && rm -rf /var/lib/apt/lists/*

# Interpreters for scripts (Scripting in sb.json, docs/SCRIPTING.md): Python with venv and pip, and Node.js with npm. C#
# scripts use the .NET SDK of this image. Ubuntu's
# own Node.js is older than the version 20 that scripts need, so it comes from the official image.
RUN apt-get update && apt-get install -y --no-install-recommends python3 python3-venv python3-pip \
    && rm -rf /var/lib/apt/lists/*
COPY --from=node:24-bookworm-slim /usr/local/bin/node /usr/local/bin/node
COPY --from=node:24-bookworm-slim /usr/local/lib/node_modules/npm /usr/local/lib/node_modules/npm
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx \
    && node --version && npm --version && python3 --version

WORKDIR /app
COPY --from=publish /app/publish .
# 8000: the default gateway listener (Listeners.Http). 9000: the management API, OpenAPI, and Swagger UI
# (Management.Port).
EXPOSE 8000
EXPOSE 9000

# Health check
# At startup Switchboard writes the URL of its liveness route (/_sb/health, answered on every listener) to
# SWITCHBOARD_HEALTHCHECK_FILE: the management listener, or the first gateway listener when management is off, on
# 127.0.0.1 with its port and http or https. -k because a certificate names the public host, not 127.0.0.1. Until the
# file exists (startup), the default management port is tried.
ENV SWITCHBOARD_HEALTHCHECK_FILE=/tmp/switchboard-health-url
HEALTHCHECK --interval=5s --timeout=5s --start-period=10s --retries=2 \
    CMD curl -fsk "$(cat /tmp/switchboard-health-url 2>/dev/null || echo http://127.0.0.1:9000/_sb/health)" || exit 1

ENTRYPOINT ["dotnet", "Switchboard.Server.dll"]