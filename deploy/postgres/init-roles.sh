#!/bin/sh
set -eu

: "${POSTGRES_OWNER_PASSWORD:?set POSTGRES_OWNER_PASSWORD}"
: "${POSTGRES_RUNTIME_PASSWORD:?set POSTGRES_RUNTIME_PASSWORD}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    -v owner_password="$POSTGRES_OWNER_PASSWORD" \
    -v runtime_password="$POSTGRES_RUNTIME_PASSWORD" \
    -v database="$POSTGRES_DB" <<'SQL'
SELECT format('CREATE ROLE backup_platform_owner LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS NOREPLICATION PASSWORD %L', :'owner_password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_platform_owner') \gexec
SELECT format('CREATE ROLE backup_platform_runtime LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS NOREPLICATION PASSWORD %L', :'runtime_password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_platform_runtime') \gexec
ALTER ROLE backup_platform_owner PASSWORD :'owner_password';
ALTER ROLE backup_platform_runtime PASSWORD :'runtime_password';
ALTER DATABASE :"database" OWNER TO backup_platform_owner;
GRANT CONNECT ON DATABASE :"database" TO backup_platform_runtime;
SQL
