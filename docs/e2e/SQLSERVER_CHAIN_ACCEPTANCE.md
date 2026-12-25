# Manual acceptance: SQL Server backup chains

This flow is run by hand in a browser and is not part of CI. It checks plan creation and editing, typed history, range and zone selection, re-confirmation after a changed plan, and the restore result with its part list. Screenshots stay under `/tmp/bp-912/` and are never committed or uploaded.

## Stack

- API, PostgreSQL and web app from `docker-compose.yml` in an own compose project and network.
- One linux-x64 agent enrolled from the Computers page. Use its own credential and staging directories.
- One SQL Server container with a database in the FULL recovery model. On the agent set `Agent__Backup__Staging__Mapping=Mapped`, `Agent__Backup__Staging__ServerDirectory` (the path inside the container) and `Agent__Backup__Staging__AgentDirectory` (the same folder on the host).
- A table that gets one row with its UTC time every 20 seconds, so a restored moment can be counted.
- Chromium at 1440x900, Turkish, light. Repeat the main screens in English and dark.

SQL Server on a port other than 1433: the new-job wizard has no port field, so save with the host only and set the port under job settings, Source.

## Start the stack

Run from the repository root. Everything local, including the generated passwords, goes to `/tmp/bp-912`, so a reboot removes it. Ports 5512, 5912, 5913, 14912 and subnet 172.29.91.0/24 must be free.

```bash
export BP=/tmp/bp-912
mkdir -p $BP/mssql/staging $BP/mssql/data $BP/agent $BP/agent-identity $BP/shots
chmod 700 $BP $BP/agent-identity
chmod 770 $BP/mssql/staging
[ -f $BP/env ] || (umask 077; r() { openssl rand -hex 16; }; cat > $BP/env <<EOF
POSTGRES_PORT=5512
POSTGRES_PASSWORD=$(r)
POSTGRES_OWNER_PASSWORD=$(r)
POSTGRES_RUNTIME_PASSWORD=$(r)
FRONTEND_PORT=5912
FRONTEND_HTTP_PORT=5913
PUBLIC_HOST=127.0.0.1
TRUSTED_PROXIES=172.29.91.10
BOOTSTRAP_ADMIN_LOGIN=admin
BOOTSTRAP_ADMIN_PASSWORD=Ad1-$(r)
E2E_PASSWORD=Us1-$(r)
MSSQL_SA_PASSWORD=Sq1-$(r)
EOF
)
cat > $BP/compose.yml <<'EOF'
services:
  postgres:
    container_name: bpchain-postgres
    ports: !override ["127.0.0.1:5512:5432"]
  api:
    container_name: bpchain-api
    environment:
      Backups__Storage__Central__AllTenants: "true"
  frontend:
    container_name: bpchain-frontend
    ports: !override ["127.0.0.1:5912:443", "127.0.0.1:5913:80"]
    networks: !override
      default:
        ipv4_address: 172.29.91.10
networks:
  default: !override
    name: bpchain
    ipam:
      config:
        - subnet: 172.29.91.0/24
EOF
set -a; . $BP/env; set +a
dc() { docker compose -p bpchain --env-file $BP/env -f docker-compose.yml -f e2e/compose/docker-compose.e2e-storage.yml -f $BP/compose.yml "$@"; }
dc up -d --build
until curl -skf -o /dev/null https://127.0.0.1:5912/api/auth/antiforgery; do sleep 2; done

dc exec -T -e BACKUP_PLATFORM_BOOTSTRAP_LOGIN=admin -e BACKUP_PLATFORM_BOOTSTRAP_PASSWORD="$BOOTSTRAP_ADMIN_PASSWORD" \
  -e BACKUP_PLATFORM_BOOTSTRAP_DISPLAY_NAME=Admin -e BACKUP_PLATFORM_BOOTSTRAP_EMAIL=admin@example.test \
  api dotnet BackupPlatform.Api.dll --bootstrap-user
dc exec -T -u 0 api install -d -m 0700 -o app -g app /app/e2e-storage
(cd e2e && bun install --frozen-lockfile && E2E_BASE_URL=https://127.0.0.1:5912 PUBLIC_HOST=127.0.0.1 bun seed.ts)

MSSQL_SA_PASSWORD="$MSSQL_SA_PASSWORD" docker run -d --name bpchain-mssql --network bpchain --user "$(id -u):10001" \
  -e HOME=/var/opt/mssql -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD -p 127.0.0.1:14912:1433 \
  -v $BP/mssql/staging:/var/opt/mssql/staging -v $BP/mssql/data:/var/opt/mssql/data mcr.microsoft.com/mssql/server:2025-latest
sq() { SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" docker exec -e SQLCMDPASSWORD bpchain-mssql /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -Q "$1"; }
until sq "SELECT 1" >/dev/null 2>&1; do sleep 2; done
sq "CREATE DATABASE Musteri912"
sq "ALTER DATABASE Musteri912 SET RECOVERY FULL"
sq "CREATE TABLE Musteri912.dbo.Olay (Id int IDENTITY PRIMARY KEY, Zaman datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME())"

docker cp bpchain-api:/app/agent-dist/backup-agent-linux-x64.tar.gz $BP/agent/
tar -xzf $BP/agent/backup-agent-linux-x64.tar.gz -C $BP/agent
curl -sf http://127.0.0.1:5913/cert.crt -o $BP/cert.pem
```

Sign in at `https://127.0.0.1:5912` as `e2e.useradmin` with `E2E_PASSWORD` from `$BP/env`. On Computers, add a Linux computer and copy only the value after `--token` from the shown command; do not run the command, it installs a system service. Then, in the same shell (it uses the variables and functions above), set `TOKEN` to that value, enroll and start the agent as your own user, and start the row writer:

```bash
export SSL_CERT_FILE=$BP/cert.pem
agent=$(echo $BP/agent/backup-agent-linux-x64-*/bin)
"$agent/BackupPlatform.Agent.Host" enroll --server https://127.0.0.1:5912 --token "$TOKEN" \
  --store-directory $BP/agent-identity --name linux-912 --non-interactive
(cd "$agent" && { Agent__Backend__BaseUri=https://127.0.0.1:5912 Agent__CredentialStoreDirectory=$BP/agent-identity \
  Agent__Backup__Staging__Mapping=Mapped Agent__Backup__Staging__ServerDirectory=/var/opt/mssql/staging \
  Agent__Backup__Staging__AgentDirectory=$BP/mssql/staging \
  nohup ./BackupPlatform.Agent.Host >> $BP/agent.log 2>&1 & echo $! > $BP/agent.pid; })
unset SSL_CERT_FILE
(while sq "INSERT Musteri912.dbo.Olay DEFAULT VALUES" >/dev/null; do sleep 20; done) & echo $! > $BP/writer.pid
```

The job's SQL Server is `127.0.0.1`, port 14912, user `sa` with `MSSQL_SA_PASSWORD`, encryption off.

To pause, run `kill $(cat $BP/agent.pid) $(cat $BP/writer.pid)` and `docker stop bpchain-mssql bpchain-frontend bpchain-api bpchain-postgres`. To continue, run `docker start bpchain-postgres bpchain-api bpchain-frontend bpchain-mssql`, then the agent and writer lines again without `enroll`. To remove it, run `docker rm -fv bpchain-mssql`, `dc down -v --rmi local` and `rm -rf $BP`.

## Flow

| # | Step | Expected |
|---|------|----------|
| 1 | Create a job with full, differential and transaction log backups. | The wizard requires an enabled full backup, asks to turn copy-only off, and shows the recovery model notice, with a warning for a SIMPLE database. |
| 2 | Change the log schedule to every 5 minutes with 1 minute grace. Save and reopen. | The saved values and the next run time of each type are shown. A type that is switched off keeps its cron, zone and grace. |
| 3 | Start the full backup, then a differential and a log backup from the Chain tab. | All three succeed. The chain card shows the base full backup, the restorable window and the member counts. |
| 4 | Stop the agent across a log time, then start it. | History shows that the log backup did not start on time, apart from runs. |
| 5 | Open History and one run of each type. | Type, time in the schedule zone and chain are shown. |
| 6 | Restore a second between two log backups into a new database. | The confirmation shows the second, the zone of the full schedule and the backups to be used. The restored table holds exactly the rows up to that second. |
| 7 | Choose the latest state explicitly, go to the confirmation, wait for the next log backup, then start. | The latest state is not preselected. A new confirmation is asked and names the new log backup. The restored table holds the rows up to the new time. |
| 8 | Open the restore result and its parts. | The restored moment, the outcome and each applied part with its type are shown with correct times. |
| 9 | Run `BACKUP LOG` outside the platform, wait for the next log backup. | The job and the chain card say the chain is broken and that a new full backup is needed. |
| 10 | Take a new full backup and choose a second between the two chains. | The second is refused with the nearest ranges before and after. |
| 11 | Open a month without restore points. | The calendar says there are none and no earlier selection can be confirmed. |
| 12 | Replace an existing database and type the wrong name. | The restore cannot be started. |
| 13 | Use an existing database name for a new database. | The check says the name already exists. |
| 14 | Stop the agent during the check, and again during a restore. | Both end with a lost-connection result that names what to check in the target database. |
| 15 | Reload the page in every wizard step, on job settings and on the restore result. | Nothing is started or changed by a reload, and input is not lost without a warning. |

Step 11 needs restore points in two months that are not adjacent. On a disposable stack this can be made by moving `BackupFinishedAt`, `LastValidRestoreTime` and `CreatedAt` of the older chain back two months in `backup_artifacts`.

## Check restored rows

```sql
SELECT COUNT(*), MAX(Zaman) FROM <restored>.dbo.Olay;
SELECT COUNT(*) FROM <source>.dbo.Olay WHERE Zaman <= '<chosen moment in UTC>';
```

Both counts must match.
