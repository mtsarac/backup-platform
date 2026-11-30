# Central storage on a mounted volume

Issue 416: a central storage root is only a directory to the provider. If the share behind it is not mounted, the empty
directory underneath is still there and a write would fill the system disk. The mount guard is opt in; without it
nothing changes.

## What the guard does

Before every central operation (upload, read, delete, enumerate, capacity) the provider reads mountinfo, never the storage.

| Writer | Setting | Check |
|---|---|---|
| Agent (host process) | `Agent__Backup__CentralStorage__RequireMount=true` | the root is a mount point in the agent's own mount table |
| API (container) | `Backups__Storage__Central__RequireMount=true` | the root is a mount point in the container |
| API, stale bind detection | also `HostMountInfoPath` and `HostMountPoint` | the container mount has the same device, file system type and source as the host mount at `HostMountPoint` |

A refused operation fails with an `InvalidConfiguration` storage error and writes nothing. Reading mountinfo cannot hang on
a failed network file system; a read that takes longer than 5 seconds is also a refusal.

The API's `/api/readiness` returns 503 with `central_mount_unavailable` when this opt-in check fails; Docker's healthcheck
uses that endpoint every 15 seconds with three failures before an unhealthy status. A 200 result only means the mount
identity check passed at that instant; it does not prove storage health or prevent the operation race described below.
With the guard disabled, directory-backed storage is unaffected. Each mountinfo read has a five-second wait bound;
the underlying synchronous read can remain blocked after a timeout.

## Deployment prerequisites (the guard does not replace them)

1. The underlying mount point directory is owned by root, mode 755 or stricter, and empty. The API and agent run as
   unprivileged users with no capabilities, so they cannot create anything in it while the share is absent.
   Verified read-only on nexus-pi and the Fedora VM on 2026-11-29 (owner root, mode 755, no children).
2. The share is mounted with options that let the service user write (for SSHFS: `allow_other`, `default_permissions`,
   a matching `idmap`).
3. API container only: bind the host's init mount table read-only and name the host mount point:

   ```yaml
   volumes:
     - /srv/backup-central:/app/central
     - /proc/1/mountinfo:/run/host-mountinfo:ro
   environment:
     Backups__Storage__Central__RequireMount: "true"
     Backups__Storage__Central__HostMountInfoPath: /run/host-mountinfo
     Backups__Storage__Central__HostMountPoint: /srv/backup-central
   ```

   Security tradeoff: this exposes the host's mount table (mount points, file system types, sources such as `user@host:/path`)
   to the API process. It contains no credentials and no file content; leave it off if that is not acceptable and rely on
   prerequisite 1 plus the in-container mount point check.

## Known limits

- The check runs before an operation, not during it. A mount lost mid-upload is only refused on the next operation, and
  an operation that passed the check can still race with an unmount.
- A bind left on a stale file system keeps accepting writes until the next check; the host comparison closes that, but only
  when `HostMountInfoPath` really is the host's init mount table. A file equal to the container's own view is rejected; other
  substitutes are not detected.
- The mount point must be exactly the configured root; a root that is a subdirectory of a mount is refused.
- Mount identity does not prove the storage is healthy or the expected volume: it compares what the kernel reports.

## Recovery

1. Remount the share on the host and confirm `findmnt /srv/backup-central`.
2. Recreate only the API container so it binds the new mount: `docker compose up -d --no-deps --force-recreate api`.
   Do not restart other services.
3. Agent: the next operation succeeds once the mount exists again; no restart is needed.
4. Check the logs for `InvalidConfiguration` central failures during the outage and retry the failed runs.
