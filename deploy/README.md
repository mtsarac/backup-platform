# Deploying

Run these commands from the repository root.

## Production

* `deploy/docker-compose.prod.yml` serves the UI and API through nginx on port 443. Set `IMAGE_TAG`, `POSTGRES_PASSWORD`, `POSTGRES_OWNER_PASSWORD`, `POSTGRES_RUNTIME_PASSWORD`, `PUBLIC_HOST`, `TLS_CERT_FILE`, `TLS_KEY_FILE`, `DATA_PROTECTION_CERT_FILE` (host path of the PKCS#12 Data Protection certificate), `DATA_PROTECTION_CERT_PASSWORD`, `BOOTSTRAP_ADMIN_LOGIN` and `BOOTSTRAP_ADMIN_PASSWORD` in a private environment file. The bootstrap step provisions the agent mTLS issuer CA into the `agent_ca` volume and the API loads it automatically, so agent enrollment needs no PKI setup; back the volume up with the server data.
* PostgreSQL starts with the superuser from `POSTGRES_PASSWORD` and `deploy/postgres/init-roles.sh` creates two login roles on the first start of an empty data directory: `backup_platform_owner` runs migrations, and `backup_platform_runtime` serves the API without superuser, BYPASSRLS or DDL rights. The API refuses to start when the runtime role's posture is wrong. An existing data volume keeps its old roles, so create the two roles and grant their passwords once by hand before switching an existing deployment.
* `deploy/docker-compose.traefik.yml` uses an existing `traefik-net` network. Set `IMAGE_TAG`, `DATA_DIR`, `PUBLIC_HOST`, `POSTGRES_PASSWORD`, `POSTGRES_OWNER_PASSWORD`, `POSTGRES_RUNTIME_PASSWORD`, `TRUSTED_PROXIES` (the Traefik address and any upstream proxy, comma-separated addresses or CIDRs), `AGENT_MTLS_ISSUER_PASSWORD`, `DATA_PROTECTION_CERT_PASSWORD` and `BOOTSTRAP_ADMIN_LOGIN`/`BOOTSTRAP_ADMIN_PASSWORD` (with optional `BOOTSTRAP_ADMIN_NAME`/`BOOTSTRAP_ADMIN_EMAIL`) in a private environment file. Place `issuer.pfx` and `data-protection.pfx` under `DATA_DIR` (see [Traefik deployment data directory](#traefik-deployment-data-directory)); persist the database, data-protection keys and agent update packages. Traefik must define the `backup-mtls` TLS option with `RequestClientCert`.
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
$DC exec api sh -c 'rm -f /app/recovery-kit/recovery-share-*.bpshare'
$DC exec api ls /app/recovery-kit
```

The listing must show only `recovery-public.pem`. The API reads that file from the volume, and the Traefik compose file uses the same volume. See [DISASTER_RECOVERY.md](../DISASTER_RECOVERY.md#install-and-the-recovery-kit).

Both proxies must remove client-supplied certificate headers before forwarding the certificate from the TLS handshake. Trust only the proxy address. An intermediary that terminates TLS before Traefik cannot forward the agent's client certificate. See the [backend request boundary](../backup-backend/README.md#request-boundary) and [mTLS setup](../e2e/README.md#agent-mtls-enrollment-and-rotation).

## Health probes

The API serves two anonymous probes:

* `/health/live` answers 200 while the process is serving and checks no dependency. The image healthcheck and any container restart policy use it, so a broken database never restarts a working process.
* `/health/ready` checks that PostgreSQL answers a trivial query, that no migrations are pending, and that the storage areas are usable, using the check code `storage` in addition to `database` and `migrations`. It answers 503 only when the database or migrations fail, or when enabled areas exist and none is usable; one broken area among usable ones, a full disk, zero areas, or all areas disabled with one still usable answers 200 with a degraded status. Route traffic and deploy gates (load balancer, reverse proxy, orchestrator rollout) use it, and it must never trigger a restart.

Readiness reads `__EFMigrationsHistory` with `BACKUP_PLATFORM_MIGRATION_CONNECTION_STRING`, because the runtime role is denied that table. The API entrypoint applies migrations before serving, so a pending migration here means the entrypoint was skipped or failed. The JSON body names only stable check codes, `pass`, `degraded` or `fail` outcomes and a short list of state codes, never area names, paths, host names, tenant data or exception text. A platform administrator sees the per-area reason in the System status view and the storage area administration responses.

The shipped proxies route exactly `/health/ready` to the API, never the web app: `backup-frontend/nginx.conf` and the Traefik API router. Any other reverse proxy must do the same, and none of them may make `/metrics` public.

## Metrics

`/metrics` serves a Prometheus document. It is off by default (`Metrics:Enabled=false`) and answers 404 then. When enabled on the ordinary listener it needs `Authorization: Bearer <Metrics:Token>`, and the API refuses to start without a token. Set `Metrics:Listener` to a loopback or private address (for example `http://127.0.0.1:9464`) to serve it on an isolated listener instead: that listener serves only `/metrics`, needs no token, and the ordinary listener answers 404.

Neither production compose file publishes a metrics port and nginx never proxies it. Scrape from another container on the compose network or add a deliberate private port mapping; never route it publicly. The instruments, label rules and series bound are in [docs/metrics.md](../docs/metrics.md).


## Traefik deployment data directory

The Traefik compose mounts files and directories from `DATA_DIR`, so create them with the right owners before the first start. The API image runs as the non-root `app` user (UID 1654) and PostgreSQL as `postgres` (UID 70 in `postgres:18-alpine`):

```bash
umask 077
install -d -m 0700 "$DATA_DIR"
install -d -m 0700 -o 1654 -g 1654 "$DATA_DIR"/dp-keys "$DATA_DIR"/gdrive-staging "$DATA_DIR"/agent-updates
install -d -m 0755 -o 70 -g 70 "$DATA_DIR"/postgres
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -keyout /tmp/issuer.key -out /tmp/issuer.crt -subj "/CN=backup-platform-agent-issuer" -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign"
openssl pkcs12 -export -inkey /tmp/issuer.key -in /tmp/issuer.crt -out "$DATA_DIR"/issuer.pfx -passout "pass:$AGENT_MTLS_ISSUER_PASSWORD"
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -keyout /tmp/dp.key -out /tmp/dp.crt -subj "/CN=backup-platform-data-protection" -addext "basicConstraints=critical,CA:TRUE"
openssl pkcs12 -export -inkey /tmp/dp.key -in /tmp/dp.crt -out "$DATA_DIR"/data-protection.pfx -passout "pass:$DATA_PROTECTION_CERT_PASSWORD"
rm -f /tmp/issuer.key /tmp/issuer.crt /tmp/dp.key /tmp/dp.crt
chown 1654:1654 "$DATA_DIR"/issuer.pfx "$DATA_DIR"/data-protection.pfx
chmod 0600 "$DATA_DIR"/issuer.pfx "$DATA_DIR"/data-protection.pfx
```

Set `AGENT_MTLS_REQUIRE_CERTIFICATE=true` to require the client certificate that agents enroll during installation. To publish signed agent updates, put the trusted signing public key (PEM, newlines escaped as `\n` inside a double-quoted value) in `AGENT_UPDATE_PUBLIC_KEY` and follow [Publishing and retiring agent updates](../e2e/README.md#publishing-and-retiring-agent-updates).

Then run the bootstrap and start the stack:

```bash
DC="docker compose -f deploy/docker-compose.traefik.yml --env-file .env"
$DC run --rm bootstrap
$DC up -d
```

## Deploying images

Never build images on a small deploy host: a build on a Raspberry Pi 5 froze the whole machine. The [Images workflow](../.github/workflows/images.yml) builds `linux/arm64` on native arm runners and pushes `ghcr.io/mtsarac/backup-platform-api` and `ghcr.io/mtsarac/backup-platform-frontend`, tagged with the full commit SHA (plus `main` on pushes to `main`). Run it for a branch or PR with `gh workflow run images.yml --ref main -f ref=<branch>` (or `-f ref=refs/pull/<n>/head`). For private packages, run `docker login ghcr.io` on the host with a token that has only `read:packages`.

