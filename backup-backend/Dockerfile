FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
RUN apt-get update && apt-get install -y --no-install-recommends zip && rm -rf /var/lib/apt/lists/*
COPY --from=golang:1.25@sha256:699337d620559a59b4a2bb298ad59611e535d2ee755a34cf2d2a98f37578dc80 /usr/local/go /usr/local/go
ENV PATH="/usr/local/go/bin:${PATH}"
WORKDIR /src

COPY Directory.Build.props Directory.Build.targets Directory.Packages.props dotnet-tools.json ./

COPY src/core/contracts/BackupPlatform.Contracts.csproj src/core/contracts/packages.lock.json src/core/contracts/
COPY src/core/domain/BackupPlatform.Domain.csproj src/core/domain/packages.lock.json src/core/domain/
COPY src/core/encryption/BackupPlatform.Encryption.csproj src/core/encryption/packages.lock.json src/core/encryption/
COPY src/core/application/BackupPlatform.Application.csproj src/core/application/packages.lock.json src/core/application/
COPY src/core/infrastructure/BackupPlatform.Infrastructure.csproj src/core/infrastructure/packages.lock.json src/core/infrastructure/
COPY src/modules/identity/BackupPlatform.Identity.csproj src/modules/identity/packages.lock.json src/modules/identity/
COPY src/modules/tenancy/BackupPlatform.Tenancy.csproj src/modules/tenancy/packages.lock.json src/modules/tenancy/
COPY src/modules/agents/BackupPlatform.Agents.csproj src/modules/agents/packages.lock.json src/modules/agents/
COPY src/modules/managed-service/BackupPlatform.ManagedService.csproj src/modules/managed-service/packages.lock.json src/modules/managed-service/
COPY src/modules/storage/BackupPlatform.Storage.csproj src/modules/storage/packages.lock.json src/modules/storage/
COPY src/modules/notifications/BackupPlatform.Notifications.csproj src/modules/notifications/packages.lock.json src/modules/notifications/
COPY src/providers/secret/abstractions/BackupPlatform.SecretProviders.Abstractions.csproj src/providers/secret/abstractions/packages.lock.json src/providers/secret/abstractions/
COPY src/providers/secret/data-protection/BackupPlatform.SecretProviders.DataProtection.csproj src/providers/secret/data-protection/packages.lock.json src/providers/secret/data-protection/
COPY src/providers/storage/abstractions/BackupPlatform.StorageProviders.Abstractions.csproj src/providers/storage/abstractions/packages.lock.json src/providers/storage/abstractions/
COPY src/providers/storage/local/BackupPlatform.StorageProviders.Local.csproj src/providers/storage/local/packages.lock.json src/providers/storage/local/
COPY src/providers/storage/central/BackupPlatform.StorageProviders.Central.csproj src/providers/storage/central/packages.lock.json src/providers/storage/central/
COPY src/providers/storage/sftp/BackupPlatform.StorageProviders.Sftp.csproj src/providers/storage/sftp/packages.lock.json src/providers/storage/sftp/
COPY src/providers/storage/google-drive/BackupPlatform.StorageProviders.GoogleDrive.csproj src/providers/storage/google-drive/packages.lock.json src/providers/storage/google-drive/
COPY src/providers/storage/s3/BackupPlatform.StorageProviders.S3.csproj src/providers/storage/s3/packages.lock.json src/providers/storage/s3/
COPY src/providers/storage/smb/BackupPlatform.StorageProviders.Smb.csproj src/providers/storage/smb/packages.lock.json src/providers/storage/smb/
COPY src/providers/storage/ftp/BackupPlatform.StorageProviders.Ftp.csproj src/providers/storage/ftp/packages.lock.json src/providers/storage/ftp/
COPY src/hosts/api/BackupPlatform.Api.csproj src/hosts/api/packages.lock.json src/hosts/api/

RUN dotnet restore --locked-mode src/hosts/api/BackupPlatform.Api.csproj

COPY deploy/ deploy/
COPY src/ src/

RUN dotnet tool restore
RUN dotnet publish src/hosts/api/BackupPlatform.Api.csproj -c Release -o /app/publish

ENV BACKUP_PLATFORM_CONNECTION_STRING="Host=dummy"
RUN dotnet ef migrations bundle --context PlatformDbContext --project src/core/infrastructure --startup-project src/core/infrastructure -o /app/publish/efbundle --no-build --configuration Release

# Build agent release packages (Windows zip & Linux x64/arm64 tar.gz)
ARG AGENT_UPDATE_TRUSTED_KEYS=
RUN mkdir -p /app/publish/agent-dist && \
    trust= && \
    if [ -n "$AGENT_UPDATE_TRUSTED_KEYS" ]; then printf '%s' "$AGENT_UPDATE_TRUSTED_KEYS" > /tmp/trusted-update-keys.json && trust=-p:AgentUpdateTrustFile=/tmp/trusted-update-keys.json; fi && \
    mkdir -p /tmp/win-stage/backup-agent-win-x64-0.0.0/bin /tmp/win-stage/backup-agent-win-x64-0.0.0/config && \
    dotnet publish src/hosts/agent/BackupPlatform.Agent.Host.csproj -c Release -r win-x64 --self-contained true -p:AgentPlatform=Windows -p:Version=0.0.0 $trust -o /tmp/win-stage/backup-agent-win-x64-0.0.0/bin && \
    if [ -n "$trust" ]; then cp /tmp/trusted-update-keys.json /tmp/win-stage/backup-agent-win-x64-0.0.0/; fi && \
    cp deploy/windows/install.ps1 deploy/windows/Uninstall-BackupAgentService.ps1 /tmp/win-stage/backup-agent-win-x64-0.0.0/ && \
    cp deploy/release/agent.settings.example.json /tmp/win-stage/backup-agent-win-x64-0.0.0/config/ && \
    sed "s/@VERSION@/0.0.0/g" deploy/release/README-agent-windows.txt > /tmp/win-stage/backup-agent-win-x64-0.0.0/README.txt && \
    (cd /tmp/win-stage && zip -qr /app/publish/agent-dist/backup-agent-win-x64.zip backup-agent-win-x64-0.0.0) && \
    rm -rf /tmp/win-stage && \
    for arch in x64 arm64; do \
      stage=/tmp/linux-stage/backup-agent-linux-$arch-0.0.0 && \
      mkdir -p $stage/bin $stage/config $stage/install && \
      dotnet publish src/hosts/agent/BackupPlatform.Agent.Host.csproj -c Release -r linux-$arch --self-contained true -p:AgentPlatform=Linux -p:Version=0.0.0 $trust -o $stage/bin && \
      cp deploy/release/agent.settings.example.json $stage/config/ && \
      cp deploy/linux/install-agent.sh deploy/linux/uninstall-agent.sh deploy/linux/backup-platform-agent.service deploy/linux/agent-environment.example $stage/install/ && \
      if [ -n "$trust" ]; then cp /tmp/trusted-update-keys.json $stage/install/; fi && \
      sed "s/@VERSION@/0.0.0/g" deploy/release/README-agent-linux.txt > $stage/README.txt && \
      tar -C /tmp/linux-stage -czf /app/publish/agent-dist/backup-agent-linux-$arch.tar.gz backup-agent-linux-$arch-0.0.0 || exit 1; \
    done && \
    rm -rf /tmp/linux-stage /tmp/trusted-update-keys.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final
WORKDIR /app
COPY --from=build /app/publish .
COPY docker-entrypoint.sh /app/
RUN chmod +x /app/docker-entrypoint.sh && chmod -R a+rX /app && mkdir -p /app/dp-keys /app/recovery-kit /app/agent-ca /app/agent-updates && chown app:app /app/dp-keys /app/recovery-kit /app/agent-ca /app/agent-updates && chmod 700 /app/dp-keys /app/agent-ca

ENV ASPNETCORE_URLS=http://+:5000 \
    ASPNETCORE_ENVIRONMENT=Production \
    Secrets__DataProtection__KeysDirectory=/app/dp-keys \
    AgentDistribution__PackagesDirectory=/app/agent-dist

EXPOSE 5000
USER app
# Liveness restarts a stuck process; readiness gates traffic and deploys and is not used here.
HEALTHCHECK --interval=15s --timeout=15s --start-period=120s --retries=3 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/5000 && printf 'GET /health/live HTTP/1.0\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["/app/docker-entrypoint.sh"]
