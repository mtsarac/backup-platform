Backup Platform Agent @VERSION@ - Windows x64
=============================================

Self-contained build: no .NET runtime has to be installed.

Contents
  bin\                              published Agent.Host (BackupPlatform.Agent.Host.exe) and its runtime
  install.ps1                       registers the Windows Service "BackupAgent" (account NT SERVICE\BackupAgent)
  Uninstall-BackupAgentService.ps1  removes the service
  config\agent.settings.example.json  configuration keys with placeholders (no secrets)

Install and enroll (elevated PowerShell)
  1. Extract to an administrator-controlled permanent folder, for example C:\Program Files\BackupAgent.
     The service runs the files in bin\ from where they are; ordinary users must not be able to replace them.
  2. In the frontend, open Agents -> Add Agent as tenant UserAdmin, select Windows and create a one-time token.
  3. From this archive's root, run:
       .\bin\BackupPlatform.Agent.Host.exe enroll --server 'https://backup.example.com' --token '<one-time-token>' --non-interactive
     Optional: --name 'Database host'. The command enrolls, installs and starts the delayed-auto Windows Service.
     Its identity is provisioned by NT SERVICE\BackupAgent with DPAPI CurrentUser and service-scoped ACLs.
     No manual secret/config/database operations are needed. Without automation options, enroll can prompt interactively.
  4. The wizard shows enrollment progress and Online after authenticated heartbeat and capability sync.
     The HTTPS certificate must already be trusted on this machine; certificate validation is not disabled.

Reruns, upgrades and uninstall
  Enrollment never silently replaces an identity. A failed attempt preserves any saved identity.
  Enrollment also issues the agent's client certificate (mTLS) to NT SERVICE\BackupAgent; its PFX password is stored with DPAPI machine
  protection, and the service environment is set so no manual step follows. A failure is reported by the installer.
  .\Uninstall-BackupAgentService.ps1
    Stops/removes the service but retains its local identity and saved server.
  .\install.ps1 -BinaryDirectory .\bin
    Reruns without a token: verifies the saved credential as the service account against the saved server (a different -BackendUri fails
    without changing anything), keeps the AgentId and starts the service. The one-line installer from Add Agent does the same on an
    enrolled computer, never uses the new token, and upgrades the program when it serves a newer version; if the upgrade fails the
    previous version, its configuration and the identity are restored.
  .\Uninstall-BackupAgentService.ps1 -RemoveIdentity
    Explicitly deletes local enrollment (alias -PurgeIdentity) and the installation directory C:\Program Files\BackupAgent, so the
    platform installer (install.ps1) no longer finds an existing installation. Does not delete/revoke the backend Agent record.
    A plain uninstall keeps that directory: it holds the binaries the reinstall above uses.

A second agent on the same computer
  install.ps1 -Instance NAME (1-16 lowercase letters, digits or hyphens) installs another agent beside the default one: service
  BackupAgent-NAME (account NT SERVICE\BackupAgent-NAME), update task BackupAgentUpdate-NAME, C:\Program Files\BackupAgent-NAME,
  C:\ProgramData\BackupAgent-NAME and C:\ProgramData\BackupAgentData-NAME. It has its own identity and enrollment token. The default
  agent keeps its names and is never touched. Pass the same -Instance to reruns and to Uninstall-BackupAgentService.ps1. With
  -BinaryDirectory, each instance needs its own extracted copy; a copy used by another instance is refused.

Windows VSS snapshots (optional, off by default)
  A file source with SnapshotKind "Vss" reads a point-in-time shadow copy through the native VSS requester API. That needs two things:
    - Features__windowsVss=true in the service environment, and
    - NT SERVICE\BackupAgent in the local Backup Operators group. The agent never runs as an administrator.
  Install with the group membership:  .\install.ps1 -BinaryDirectory .\bin -EnableVss
  The installer prints a warning first: Backup Operators carries SeBackupPrivilege and SeRestorePrivilege (any file can be read or
  written once they are enabled; the agent leaves them disabled). Without -EnableVss the group is never touched, and the first
  VSS backup fails with the cause "PermissionDenied" instead of a generic staging error.
  Uninstall-BackupAgentService.ps1 removes the membership again only if the installer added it. A membership you added by hand stays.
  The shadow copy is created for the backup, owned by the agent process and released when the backup ends; if the agent is killed
  Windows removes it. No other shadow copy on the machine is ever touched.
  Verified on Windows 11. Windows Server has not been verified.

The installer prepares the working folders so backups run without extra setup: C:\ProgramData\BackupAgentData\staging (SQL Server
backup files pass through here; a local SQL Server service account is given write access to this folder only) and
C:\ProgramData\BackupAgentData\backups (backups stored on this computer). Uninstall never deletes them. The newest PostgreSQL client
tools under Program Files\PostgreSQL are found and configured automatically. Other storage settings are documented in
config\agent.settings.example.json. SQL Server credentials are stored in the platform and fetched by the agent; never put Agent
or SQL Server credentials in that file.

Limitations of this release
  - A backend that sets AgentDistribution__PackagesDirectory serves this archive plus a guided/automatic one-line installer
    (see the repository README). This archive can still be extracted and enrolled manually as described above.
  - The binaries and installer scripts are not code-signed.

Verify the download with the SHA256SUMS.txt file attached to the release. install.ps1 also checks the package against the server's /api/agent-dist/SHA256SUMS.txt (same origin: it detects corruption, not a compromised server); pass -Sha256 <hash> from the release file to pin the package independently.
