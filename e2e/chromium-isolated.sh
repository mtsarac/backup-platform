#!/usr/bin/env bash
chromium="${CHROMIUM_REAL_PATH:-/usr/bin/chromium}"
args=()
for a in "$@"; do
  case "$a" in --log-net-log=*) a="$a.$$"; nl="${a#--log-net-log=}";; esac
  args+=("$a")
done
if [ "${E2E_NETNS:-1}" = 0 ] || ! command -v pasta >/dev/null; then exec "$chromium" "${args[@]}"; fi
unshare -Urn sh -c 'kill -STOP $$; exec "$@"' sh "$chromium" "${args[@]}" &
pid=$!
trap 'kill -TERM $pid 2>/dev/null' TERM INT
while ! grep -q '^State:.*T' /proc/$pid/status 2>/dev/null; do sleep 0.01; done
pasta -4 --config-net -q "$pid" || { kill -KILL "$pid"; exit 1; }
if [ -n "$nl" ]; then
  nsenter --preserve-credentials -U -n -t "$pid" ip -ts monitor link address route > "$nl.ns.log" 2>&1 &
  mon=$!
fi
for _ in $(seq 1 50); do
  nsenter --preserve-credentials -U -n -t "$pid" ip -6 addr show scope link | grep -q inet6 || break
  sleep 0.1
done
if [ -n "${E2E_NETNS_ROUTE:-}" ]; then
  host_addr="$(ip -4 route get 1.1.1.1 | awk '/src/{print $NF; exit}')"
  host_dev="$(ip -4 route get 1.1.1.1 | awk '{for (i = 1; i <= NF; i++) if ($i == "dev") {print $(i + 1); exit}}')"
  nsenter --preserve-credentials -U -n -t "$pid" ip route add "$E2E_NETNS_ROUTE" via "$host_addr" dev "$host_dev"
fi
kill -CONT "$pid"
wait "$pid"; rc=$?
[ -n "$mon" ] && kill "$mon" 2>/dev/null
exit $rc
