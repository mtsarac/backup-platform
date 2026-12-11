#!/usr/bin/env bash
set -euo pipefail
ROWS=${ROWS:-1000000}
PSQL="sudo -u postgres psql -qtA"
if [ "${1:-seed}" = drop ]; then $PSQL -c "drop database if exists e2e_big"; echo drop-ok; exit 0; fi
have=$($PSQL -d e2e_big -c "select count(*) from big" 2>/dev/null || echo 0)
if [ "$have" = "$ROWS" ]; then echo "seed-ok (already $ROWS rows)"; exit 0; fi
$PSQL -c "drop database if exists e2e_big" && $PSQL -c "create database e2e_big owner bp_e2e"
$PSQL -v ON_ERROR_STOP=1 -d e2e_big <<SQL
select setseed(0.42);
create table big(id int primary key, name text, payload text);
alter table big owner to bp_e2e;
insert into big select g, 'row'||g, (select string_agg(md5(random()::text||g||k), '') from generate_series(1,32) k)  from generate_series(1,$ROWS) g;
SQL
$PSQL -d e2e_big -c "select pg_size_pretty(pg_database_size('e2e_big'))"
echo seed-ok
