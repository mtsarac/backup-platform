# Central storage on a mounted volume

## When the mount model is appropriate

Customers use central storage over HTTPS: the agent uploads each backup to the API, which stores it under the tenant's
own scope, computes its size and SHA-256 itself, and enforces the tenant's package while writing. Nothing has to be
mounted on a customer machine, and this is the default (`Agent__Backup__CentralUpload` is on, `Features__mountedCentral`
is off).

Mounting the central share on agents is an option only for a trusted internal network that the platform operator runs
end to end, where every agent host with the mount is the operator's own. To use it, set `Features__mountedCentral=true`
on the API and, on each such agent, `Agent__Backup__CentralUpload=false` plus the `Agent__Backup__CentralStorage__*`
settings below. Its limits compared with HTTPS upload:

- Tenant isolation rests on filesystem permissions on the share, not on the platform: a host that mounts the share can
  read or write whatever its account may reach there.
- The size and checksum of a stored backup are reported by the agent instead of being computed by the API.
- The quota is checked against the agent's reservation, not while the API writes the bytes.
- A lost or replaced mount can still swallow writes; the guard below narrows that window but cannot close it (see
  Known limits).

Never give the mount to a customer-run machine. Issue 416 tracks the mount-safety work for this internal option.

## Mount loss

A central storage root is only a directory to the provider. If the share behind it is not mounted, the empty
directory underneath is still there and a write would fill the system disk. The mount guard is opt in; without it
nothing changes.

## What the guard does

Before central operations the provider reads mountinfo. For a guarded write it also checks the mount instance before
publication, after publication and after write errors.

| Writer | Setting | Check |
|---|---|---|
| Agent (host process) | `Agent__Backup__CentralStorage__RequireMount=true` | the root is a mount point with the configured source and filesystem type |
| API (container) | `Backups__Storage__Central__RequireMount=true` | the root is a mount point in the container |
| API, stale bind detection | also `HostMountInfoPath` and `HostMountPoint` | the container mount has the same device, filesystem type and source as the host mount at `HostMountPoint` |

A failed check reports `InvalidConfiguration`, which is not automatically retried. Mountinfo, UUID and marker reads have
a five-second wait bound; the underlying synchronous read can remain blocked after a timeout. A write that loses its
mount can leave a partial file or published object on the old filesystem and must be investigated.

The container healthcheck calls `/health/live`, which only proves the process is serving, so a storage failure does not
restart the container. `/health/ready` checks the database and pending migrations and gates traffic and deploys. The
mount guard is enforced on central operations themselves, so a lost mount fails the write rather than being reported by
a probe. A successful operation only means the mount identity check passed at that instant; it does not prove storage
health or prevent the operation race described below. With the guard disabled, directory-backed storage is unaffected.
Each mountinfo read has a five-second wait bound; the underlying synchronous read can remain blocked after a timeout.

## Deployment prerequisites (the guard does not replace them)

1. The underlying mount point directory is owned by root, mode 755 or stricter, and empty. The API and agent run as
   unprivileged users with no capabilities, so they cannot create anything in it while the share is absent.
   Verified read-only on a deployment host and the Fedora VM (owner root, mode 755, no children).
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

### Agent mount identity

On Linux, `RequireMount=true` also requires `Agent__Backup__CentralStorage__ExpectedMountSource` and
`Agent__Backup__CentralStorage__ExpectedMountFsType`. With the intended volume mounted, inspect its exact values using
`findmnt --mountpoint /path/to/central --output TARGET,SOURCE,FSTYPE,UUID`. Set the source and type to the values shown.
If the filesystem has a UUID, also set `Agent__Backup__CentralStorage__ExpectedMountUuid` to that UUID; the agent resolves
the corresponding `/dev/disk/by-uuid` link and compares it with the mounted source. The link must be available to the agent.

For filesystems without a UUID, an operator may provision a random token in `.backup-platform-mount-id` at the mounted
root and configure the matching `Agent__Backup__CentralStorage__ExpectedMountMarker`. For example, generate a token with
`openssl rand -hex 32`, write it to that file on the verified mounted volume, and configure the same value. Protect the
file from untrusted modification. The check reads at most 129 characters and fails closed if it cannot read the file.
The marker is not a secret or an authentication mechanism and a filesystem clone containing it passes the check.

When provisioning, confirm the volume is the intended destination before recording these values. A replacement with
different configured values is refused even after an agent restart. If the intended filesystem is deliberately replaced,
verify the new destination, update the configured values and marker as applicable, restart the agent, and retry failed runs.
An identity change during a write is reported as `InvalidConfiguration`; inspect both filesystems for partial or published
objects before retrying. The source and type may be identical on two different filesystems, and a marker can be copied.

## Known limits

- The checks are not atomic with filesystem operations. A mount can change between the final check and acknowledgement,
  or disappear and return with the same observable identity between checks. The checks do not prove durable storage.
- A changed mount instance during a write is detected when a check observes it, including on an I/O error. A retry after
  an agent crash or restart is checked against stable configured attributes, not the prior mount instance. Identical
  source and type, copied UUIDs or markers, and kernel mount ID reuse can evade detection.
- A stale API bind is rejected only when `HostMountInfoPath` really is the host's init mount table. A file equal to the
  container's own view is rejected; other substitutes are not detected.
- The mount point must be exactly the configured root; a root that is a subdirectory of a mount is refused.
- Keep the hidden mountpoint non-writable by the service accounts even with the guard enabled.

## Recovery

1. Remount the share on the host and confirm `findmnt /srv/backup-central`.
2. Recreate only the API container so it binds the new mount: `docker compose up -d --no-deps --force-recreate api`.
3. Agent: verify that the remounted source, type, UUID and marker match the configured values before retrying.
4. Check the logs for `InvalidConfiguration` central failures during the outage and inspect possible partial objects.
   Retry only after confirming the intended volume and the outcome of the failed operation.
