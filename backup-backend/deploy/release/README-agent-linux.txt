Backup Platform Agent @VERSION@ - Linux
===========================================

Self-contained build: no .NET runtime has to be installed.

Contents
  bin/                              published Agent.Host (BackupPlatform.Agent.Host) and its runtime
  config/agent.settings.example.json  configuration keys with placeholders (no secrets)

Enroll and run (same Unix account)
  1. In the frontend, open Agents -> Add Agent as tenant Owner/Admin, select Linux and create a one-time token.
  2. From this archive's root:
       ./bin/BackupPlatform.Agent.Host enroll --server 'https://backup.example.com' --token '<one-time-token>' --store-directory "$HOME/.local/share/backup-agent" --non-interactive
       ./bin/BackupPlatform.Agent.Host --store-directory "$HOME/.local/share/backup-agent"
     Optional enrollment flag: --name 'Database host'. Interactive enroll also supports hidden token input.
  3. The wizard shows Online after authenticated heartbeat and capability sync. The host handles SIGTERM gracefully.

The permanent identity and server are stored owner-only (directory 0700, files 0600), not in appsettings or output.
Existing enrollment is refused without overwriting identity. Restart using the same account and store retains AgentId.
The default service-style store is /var/lib/backup-agent; the commands above use an unprivileged per-user store.
Use a trusted HTTPS certificate; validation is never disabled.

Backup-specific configuration uses Agent__... environment variables or bin/appsettings.json. SQL Server credentials
are supplied as BACKUP_AGENT_SECRET_<reference> environment variables (JSON {"userName":"...","password":"..."}).

Install as a service (recommended)
  The archive carries install/install-agent.sh, the one Linux installer. As root, from this archive's root:
       bash install/install-agent.sh "$PWD/bin" <version>
  then enroll as the service account and start it:
       runuser -u backup-agent -- /opt/backup-platform-agent/current/BackupPlatform.Agent.Host enroll --server 'https://backup.example.com' --store-directory /var/lib/backup-platform-agent/identity
       systemctl start backup-platform-agent.service
  A backend that sets AgentDistribution__PackagesDirectory serves the same installer as a one-liner (Agents -> Add Agent) that also
  downloads this archive for the machine's CPU (x64 or arm64), enrolls the agent and its client certificate, then starts the service.
  Certificate enrollment must be enabled on the backend. An enrollment key is single-use; if agent enrollment fails, create a new key.
  Uninstall: as root, `bash /usr/local/sbin/backup-platform-agent-uninstall` removes the service and keeps identity and releases.
  Add --remove-identity to erase the local identity, certificate, mTLS password, service override and /opt/backup-platform-agent.
  Purge does not contact the backend; revoke the agent in the web UI. Backups, staging and other configuration are preserved.
  Service rights: the installer creates a dedicated backup-agent user with CAP_DAC_READ_SEARCH as its only Linux capability
  for reading all local files during backups, while child tools (such as pg_dump and snapshot commands) run through the
  host wrapper with capabilities cleared, cleaned environment, and default signals restored. The service is confined with
  ReadWritePaths to /opt/backup-platform-agent (where supervisor is root-owned), /var/lib/backup-platform-agent (ready
  folders are /var/lib/backup-platform-agent/restored and /var/lib/backup-platform-agent/storage), plus any folders
  explicitly passed with --write-roots DIR. Write roots require POSIX ACL support (checked before enrollment), reject
  symlinks, group/world-writable segments, and root-owned segments inside home folders, keep missing write folders
  non-fatal at service start, and remove the agent ACL on uninstall.
  A second agent on the same host: add --instance NAME (1-16 lowercase letters, digits or hyphens) to the one-line installer, or pass
  NAME as a third argument to `install/install-agent.sh "$PWD/bin" <version> NAME`. It gets its own unit backup-platform-agent-NAME,
  account backup-agent-NAME and /opt, /var/lib and /etc directories ending in -NAME; the default agent is never touched. Use the
  same name for reruns and for the uninstaller (`--instance NAME`).

Limitations of this release
  - The binaries and installer scripts are not code-signed.

Verify the download with the SHA256SUMS.txt file attached to the release. The one-line installer also checks the package against the server's /api/agent-dist/SHA256SUMS.txt (same origin: it detects corruption, not a compromised server); pass --sha256 <hash> from the release file to pin the package independently.
