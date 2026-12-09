# Deploying

Run these commands from the repository root.

## Production

* `deploy/docker-compose.prod.yml` serves the UI and API through nginx on port 443. Set `IMAGE_TAG`, `POSTGRES_PASSWORD`, `PUBLIC_HOST`, `TLS_CERT_FILE`, `TLS_KEY_FILE`, `BOOTSTRAP_ADMIN_LOGIN` and `BOOTSTRAP_ADMIN_PASSWORD` in a private environment file. The production compose file does not itself configure an agent mTLS issuer: provision and configure it explicitly before relying on agent mTLS.
* `deploy/docker-compose.traefik.yml` uses an existing `traefik-net` network. Set `IMAGE_TAG`, `DATA_DIR`, `PUBLIC_HOST`, `POSTGRES_PASSWORD`, `TRUSTED_PROXIES` (the Traefik address and any upstream proxy, comma-separated addresses or CIDRs), `AGENT_MTLS_ISSUER_PASSWORD` and `DATA_PROTECTION_CERT_PASSWORD`. Place `issuer.pfx` and `data-protection.pfx` under `DATA_DIR`; persist the database, data-protection keys and agent update packages. Traefik must define the `backup-mtls` TLS option with `RequestClientCert`.
* Configure Google Drive OAuth with `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` and `GOOGLE_REDIRECT_URI` when used. Passkey relying-party ID and origin are set from `PUBLIC_HOST` by the production compose files.

For nginx, start the first administrator and stack after preparing `.env.prod`:

```bash
docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod run --rm bootstrap
docker compose -f deploy/docker-compose.prod.yml --env-file .env.prod up -d
```

Both proxies must remove client-supplied certificate headers before forwarding the certificate from the TLS handshake. Trust only the proxy address. An intermediary that terminates TLS before Traefik cannot forward the agent's client certificate. See the [backend request boundary](../backup-backend/README.md#request-boundary) and [mTLS setup](../scripts/README.md#agent-mtls-enrollment-and-rotation).

## Deploying images

Never run `docker build` (or `compose up --build`) on nexus-pi. A build there froze the whole Raspberry Pi 5. The [Images workflow](../.github/workflows/images.yml) builds `linux/arm64` on native arm runners and pushes `ghcr.io/mtsarac/backup-platform-api` and `ghcr.io/mtsarac/backup-platform-frontend`, tagged with the full commit SHA (plus `main` on pushes to `main`). Run it for a branch or PR with `gh workflow run images.yml --ref main -f ref=<branch>` (or `-f ref=refs/pull/<n>/head`). For private packages, run `docker login ghcr.io` on the Pi with a token that has only `read:packages`.

For the Traefik deployment on nexus-pi, use the compose project in `~/homelab/server/backup-platform` and retain its central storage override. Install the reviewed `deploy/docker-compose.traefik.yml` and `backup-frontend/nginx.traefik.conf` for the target revision in `/srv/backup-platform/source` before deploying. Set `NEW` to the full commit SHA of a successful Images run:

```bash
cd ~/homelab/server/backup-platform
set -eu
umask 077
sudo docker compose exec -T postgres pg_dump -U postgres -Fc backup_platform > "/srv/backup-platform/backups/pre-$NEW.dump"
test -s "/srv/backup-platform/backups/pre-$NEW.dump"
sudo docker compose exec -T postgres pg_restore -l < "/srv/backup-platform/backups/pre-$NEW.dump" > /dev/null
for s in api frontend; do sudo docker tag "$(sudo docker compose images -q "$s")" "backup-platform-$s:rollback-pre-$NEW"; done
# Record the previous IMAGE_TAG and set IMAGE_TAG to $NEW in /srv/backup-platform/.env.
sudo docker compose pull api frontend
sudo docker compose up -d --no-build --no-deps --wait api frontend
sudo docker inspect backup-platform-api-1 backup-platform-frontend-1 --format '{{.Name}} {{index .Config.Labels "org.opencontainers.image.revision"}} {{.Image}}'
```

Both revision labels must equal `$NEW`. To roll back, retag each saved rollback image as `ghcr.io/mtsarac/backup-platform-<service>:rollback`, set `IMAGE_TAG=rollback`, and run `sudo docker compose up -d --no-build --no-deps api frontend`. Image rollback does not reverse database migrations; retain the dump.
