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
  2. In the frontend, open Agents -> Add Agent as tenant Owner/Admin, select Windows and create a one-time token.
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

Windows agent file access
  The service account NT SERVICE\BackupAgent is a normal non-administrator virtual account. The installer grants it exactly one LSA
  account right, SeBackupPrivilege ("Back up files and directories"), and never adds it to Backup Operators or grants SeRestorePrivilege.
  The agent enables SeBackupPrivilege only on a duplicated thread token around reading source files and listing folders for the picker;
  the process token keeps it disabled, so programs the agent starts (pg_dump, sqlcmd and others) never inherit it. Source files are
  opened read-only with FILE_FLAG_BACKUP_SEMANTICS and the final path of every opened handle is checked: symbolic links and junctions
  cannot lead outside the chosen source. ACLs are kept in the backup as before; a restore does not promise to set an ACL the account
  cannot set with its normal rights.
  Uninstall removes the SeBackupPrivilege account right again and leaves restored files.
  Narrow readable folders with -FileRoots DIR (repeatable, existing absolute directories); without it the picker offers every drive
  except Windows, System Volume Information, $Recycle.Bin, Recovery, pagefile/hiberfil/swapfile and the agent's own keys and staging.
  Restore writes with normal rights to the ready folder C:\ProgramData\BackupAgentData\restored (created by the installer with an ACL
  for the service account); an administrator moves the restored files from there. The ready folder for local disks is
  C:\ProgramData\BackupAgentData\storage. Grant write access to additional folders with -WriteRoots DIR (repeatable, existing absolute
  non-link directories); the installer grants the service account Modify on exactly those folders. SeRestorePrivilege is never used.

Windows VSS snapshots (optional, off by default)
  A file source with SnapshotKind "Vss" reads a point-in-time shadow copy through the native VSS requester API. That needs two things:
    - Features__windowsVss=true in the service environment, and
    - NT SERVICE\BackupAgent in the local Backup Operators group (install with -EnableVss).
  -EnableVss keeps Backup Operators because the Volume Shadow Copy Service COM server grants DCOM Local Activation to that group
  (without it CreateVssBackupComponents cannot initialize the requester), and the group carries SeBackupPrivilege and
  SeRestorePrivilege for VSS shadow-copy reads and VSS restores. The agent still uses only SeBackupPrivilege for normal source reads
  and normal rights for restores; it never enables SeRestorePrivilege. The account is NOT made a local administrator.
  The installer prints a warning first and marks the group membership in the service registry key. Uninstall removes the membership
  again only if this installer added it. Without -EnableVss a VSS source fails with "PermissionDenied" instead of a generic staging error.
  The shadow copy is created for the backup, owned by the agent process and released when the backup ends; if the agent is killed
  Windows removes it. No other shadow copy on the machine is ever touched.
  Verified on Windows 11. Windows Server has not been verified.

The installer prepares the working folders so backups run without extra setup: C:\ProgramData\BackupAgentData\staging (SQL Server
backup files pass through here; a local SQL Server service account is given write access to this folder only) and
C:\ProgramData\BackupAgentData\backups (backups stored on this computer). Uninstall never deletes them. The newest PostgreSQL client
tools under Program Files\PostgreSQL are found and configured automatically. Other storage settings and SQL Server credentials are
documented in config\agent.settings.example.json. Never put Agent permanent credentials in that file.

Limitations of this release
  - A backend that sets AgentDistribution__PackagesDirectory serves this archive plus a guided/automatic one-line installer
    (see the repository README). This archive can still be extracted and enrolled manually as described above.
  - The binaries and installer scripts are not code-signed.

Verify the download with the SHA256SUMS.txt file attached to the release. install.ps1 also checks the package against the server's /api/agent-dist/SHA256SUMS.txt (same origin: it detects corruption, not a compromised server); pass -Sha256 <hash> from the release file to pin the package independently.
