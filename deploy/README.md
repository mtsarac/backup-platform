# Deploying

Run these commands from the repository root.

## Production

* `deploy/docker-compose.prod.yml` serves the UI and API through nginx on port 443. Set `IMAGE_TAG`, `POSTGRES_PASSWORD`, `PUBLIC_HOST`, `TLS_CERT_FILE`, `TLS_KEY_FILE`, `BOOTSTRAP_ADMIN_LOGIN` and `BOOTSTRAP_ADMIN_PASSWORD` in a private environment file. The bootstrap step provisions the agent mTLS issuer CA into the `agent_ca` volume and the API loads it automatically, so agent enrollment needs no PKI setup; back the volume up with the server data.
* `deploy/docker-compose.traefik.yml` uses an existing `traefik-net` network. Set `IMAGE_TAG`, `DATA_DIR`, `PUBLIC_HOST`, `POSTGRES_PASSWORD`, `TRUSTED_PROXIES` (the Traefik address and any upstream proxy, comma-separated addresses or CIDRs), `AGENT_MTLS_ISSUER_PASSWORD` and `DATA_PROTECTION_CERT_PASSWORD`. Place `issuer.pfx` and `data-protection.pfx` under `DATA_DIR`; persist the database, data-protection keys and agent update packages. Traefik must define the `backup-mtls` TLS option with `RequestClientCert`.
* Configure Google Drive OAuth with `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and `GOOGLE_REDIRECT_URI` when used. Passkey relying-party ID and origin are set from `PUBLIC_HOST` by the production compose files.

For nginx, start the first administrator and stack after preparing `.env.prod`:

```bash
docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod run --rm bootstrap
docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod up -d
```

If the bootstrap one-off fails it can stay behind as an unhealthy running container named `backup-platform-bootstrap-run-<id>`. Inspect it, then remove it before retrying:

```bash
docker ps -a --filter name=backup-platform-bootstrap
docker logs backup-platform-bootstrap-run-<id>
docker rm -f backup-platform-bootstrap-run-<id>
```

The bootstrap step also creates the platform recovery key in the `recovery_kit` volume. Verify the kit before deleting the shares from the server:

```bash
$DC exec api ls -l /app/recovery-kit
```

Expect `recovery-public.pem` plus `recovery-share-1-of-5.bpshare` through `recovery-share-5-of-5.bpshare`. Once the stack is up, copy the shares out and delete them from the server:

```bash
DC="docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod"
$DC cp api:/app/recovery-kit ./recovery-kit
$DC exec api rm -f /app/recovery-kit/recovery-share-*.bpshare
```

The API reads `recovery-public.pem` from that volume, and the Traefik compose file uses the same volume. See [DISASTER_RECOVERY.md](../DISASTER_RECOVERY.md#install-and-the-recovery-kit).

Both proxies must remove client-supplied certificate headers before forwarding the certificate from the TLS handshake. Trust only the proxy address. An intermediary that terminates TLS before Traefik cannot forward the agent's client certificate. See the [backend request boundary](../backup-backend/README.md#request-boundary) and [mTLS setup](../scripts/README.md#agent-mtls-enrollment-and-rotation).

## Deploying images

Never build images on a small deploy host: a build on a Raspberry Pi 5 froze the whole machine. The [Images workflow](../.github/workflows/images.yml) builds `linux/arm64` on native arm runners and pushes `ghcr.io/mtsarac/backup-platform-api` and `ghcr.io/mtsarac/backup-platform-frontend`, tagged with the full commit SHA (plus `main` on pushes to `main`). Run it for a branch or PR with `gh workflow run images.yml --ref main -f ref=<branch>` (or `-f ref=refs/pull/<n>/head`). For private packages, run `docker login ghcr.io` on the host with a token that has only `read:packages`.

To update a Traefik deployment, set `NEW` to the full commit SHA of a successful Images run and `ENVFILE` to your private environment file. The compose file and `backup-frontend/nginx.traefik.conf` of the target revision must be the ones in the checkout you run from. Host paths below are examples; use your `DATA_DIR` and backup directory:

```bash
set -eu
umask 077
DC="docker compose -f deploy/docker-compose.traefik.yml --env-file $ENVFILE"
$DC exec -T postgres pg_dump -U postgres -Fc backup_platform > "$BACKUP_DIR/pre-$NEW.dump"
test -s "$BACKUP_DIR/pre-$NEW.dump"
$DC exec -T postgres pg_restore -l < "$BACKUP_DIR/pre-$NEW.dump" > /dev/null
for s in api frontend; do docker tag "$($DC images -q "$s")" "backup-platform-$s:rollback-pre-$NEW"; done
# Record the previous IMAGE_TAG and set IMAGE_TAG to $NEW in $ENVFILE.
$DC pull api frontend
$DC up -d --no-build --no-deps --wait api frontend
docker inspect backup-platform-api-1 backup-platform-frontend-1 --format '{{.Name}} {{index .Config.Labels "org.opencontainers.image.revision"}} {{.Image}}'
```

Both revision labels must equal `$NEW`. To roll back, retag each saved rollback image as `ghcr.io/mtsarac/backup-platform-<service>:rollback`, set `IMAGE_TAG=rollback`, and run `$DC up -d --no-build --no-deps api frontend`. Image rollback does not reverse database migrations; retain the dump.
