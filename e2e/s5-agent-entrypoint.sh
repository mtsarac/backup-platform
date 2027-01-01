#!/usr/bin/env bash
set -euo pipefail
AGENT_HOME=/var/lib/s5-agent
mkdir -p "$AGENT_HOME/store" "$AGENT_HOME/data" "$AGENT_HOME/staging"
chmod 700 "$AGENT_HOME/store"
if [ ! -f "$AGENT_HOME/bin/BackupPlatform.Agent.Host" ]; then
  tar -xzf /app/agent-dist/backup-agent-linux-x64.tar.gz -C "$AGENT_HOME" --strip-components=1
  chmod +x "$AGENT_HOME/bin/BackupPlatform.Agent.Host"
fi
cat /etc/nginx/certs/cert.pem /etc/ssl/s5-minio.crt > "$AGENT_HOME/ca.pem"
chmod 644 "$AGENT_HOME/ca.pem"
export SSL_CERT_FILE="$AGENT_HOME/ca.pem"
export AGENT_MTLS_CERTIFICATE_PATH="$AGENT_HOME/store/client-certificate.pfx"
printf '%s' "$(openssl rand -base64 32)" > "$AGENT_HOME/mtls.pass"
chmod 600 "$AGENT_HOME/mtls.pass"
export AGENT_MTLS_CERTIFICATE_PASSWORD_FILE="$AGENT_HOME/mtls.pass"
if [ -n "${S5_AGENT_TOKEN:-}" ] && [ ! -f "$AGENT_HOME/store/agent-identity.json" ]; then
  "$AGENT_HOME/bin/BackupPlatform.Agent.Host" enroll --non-interactive \
    --server https://frontend:443 --token "$S5_AGENT_TOKEN" --name "${S5_AGENT_NAME:-s5-real-agent}" \
    --store-directory "$AGENT_HOME/store"
fi
"$AGENT_HOME/bin/BackupPlatform.Agent.Host" certificate enroll "$AGENT_HOME/store"
exec "$AGENT_HOME/bin/BackupPlatform.Agent.Host" --store-directory "$AGENT_HOME/store"
