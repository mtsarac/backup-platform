#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
IMAGE=$(sed -n 's/^FROM \(nginx:alpine@sha256:[0-9a-f]*\).*/\1/p' Dockerfile)
tmp=$(mktemp -d); net="nginx-smoke-$$"
cleanup() { docker rm -f "$net-api" "$net-web" "$net-web-traefik" >/dev/null 2>&1 || true; docker network rm "$net" >/dev/null 2>&1 || true; rm -rf "$tmp"; }
trap cleanup EXIT
mkdir -p "$tmp/certs" "$tmp/html"
openssl req -x509 -newkey rsa:2048 -nodes -keyout "$tmp/certs/key.pem" -out "$tmp/certs/cert.pem" -days 1 -subj /CN=localhost 2>/dev/null
echo ok > "$tmp/html/index.html"
head -c 4096 /dev/zero | tr '\0' 'a' > "$tmp/html/app.js"
cp public/favicon.ico public/favicon.svg "$tmp/html/"
cat > "$tmp/api.conf" <<'C'
server { listen 5000; client_max_body_size 0; location / { add_header X-Seen-Xff "$http_x_forwarded_for" always; add_header X-Seen-Cert "$http_x_client_cert" always; return 200 "api $request_uri"; } }
C
docker network create "$net" >/dev/null
docker run -d --name "$net-api" --network "$net" --network-alias api -v "$tmp/api.conf:/etc/nginx/conf.d/default.conf:ro" "$IMAGE" >/dev/null
docker run -d --name "$net-web" --network "$net" -p 127.0.0.1:0:443 \
  -v "$PWD/nginx.conf:/etc/nginx/conf.d/default.conf:ro" -v "$PWD/snippets:/etc/nginx/snippets:ro" \
  -v "$tmp/certs:/etc/nginx/certs:ro" -v "$tmp/html:/usr/share/nginx/html:ro" "$IMAGE" >/dev/null
docker run -d --name "$net-web-traefik" --network "$net" -p 127.0.0.1:0:80 \
  -v "$PWD/nginx.traefik.conf:/etc/nginx/conf.d/default.conf:ro" -v "$PWD/snippets:/etc/nginx/snippets:ro" \
  -v "$tmp/html:/usr/share/nginx/html:ro" "$IMAGE" >/dev/null
port=$(docker port "$net-web" 443/tcp | head -1 | sed 's/.*://')
traefik_port=$(docker port "$net-web-traefik" 80/tcp | head -1 | sed 's/.*://')
for _ in $(seq 30); do curl -ksf "https://127.0.0.1:$port/" >/dev/null && break; sleep 0.5; done
for _ in $(seq 30); do curl -sf "http://127.0.0.1:$traefik_port/" >/dev/null && break; sleep 0.5; done

fail=0
check() { if ! grep -qi "$2" <<<"$1"; then echo "FAIL: missing $2"; fail=1; fi; }
spa=$(curl -ksi "https://127.0.0.1:$port/")
for h in "content-security-policy:.*frame-ancestors 'none'" "strict-transport-security:" "x-content-type-options: nosniff" "x-frame-options: DENY" "referrer-policy: no-referrer"; do check "$spa" "$h"; done
check "$(curl -ks -D - -o /dev/null -H 'Accept-Encoding: gzip' "https://127.0.0.1:$port/app.js")" "content-encoding: gzip"
for base in "https://127.0.0.1:$port" "http://127.0.0.1:$traefik_port"; do
  for icon in favicon.ico favicon.svg; do
    check "$(curl -ks -D - -o /dev/null "$base/$icon")" "cache-control: public, max-age=86400"
  done
done
mv "$tmp/html/favicon.ico" "$tmp/html/favicon.ico.hidden"
for base in "https://127.0.0.1:$port" "http://127.0.0.1:$traefik_port"; do
  code=$(curl -ks -o "$tmp/body" -w '%{http_code}' "$base/favicon.ico")
  [ "$code" = "404" ] || { echo "FAIL: missing favicon at $base returned $code, expected 404"; fail=1; }
  ! grep -qx ok "$tmp/body" || { echo "FAIL: missing favicon at $base returned the SPA shell"; fail=1; }
done
mv "$tmp/html/favicon.ico.hidden" "$tmp/html/favicon.ico"
for path in / /login /LOGIN /privacy /forgot-password /reset-password /verify-email /account /account/security /sessions /tenants/tenant-a/settings /tenants/tenant-a/backup-jobs/new /platform /platform/tenants /platform/storage/connections; do
  code=$(curl -ks -o "$tmp/body" -w '%{http_code}' "https://127.0.0.1:$port$path")
  [ "$code" = "200" ] || { echo "FAIL: $path returned $code, expected 200"; fail=1; }
  grep -qx ok "$tmp/body" || { echo "FAIL: $path did not return the SPA shell"; fail=1; }
done
for path in /no-such-page /loginx /tenantsx /platformx /accountx; do
  code=$(curl -ks -o "$tmp/body" -w '%{http_code}' "https://127.0.0.1:$port$path")
  [ "$code" = "404" ] || { echo "FAIL: $path returned $code, expected 404"; fail=1; }
  grep -qx ok "$tmp/body" || { echo "FAIL: $path returned 404 without the SPA shell"; fail=1; }
done
code=$(curl -ks -o "$tmp/body" -w '%{http_code}' "https://127.0.0.1:$port/assets/nope.js")
[ "$code" = "404" ] || { echo "FAIL: /assets/nope.js returned $code, expected 404"; fail=1; }
! grep -qx ok "$tmp/body" || { echo "FAIL: /assets/nope.js returned the SPA shell"; fail=1; }
api=$(curl -ksi -H 'X-Forwarded-For: 6.6.6.6' "https://127.0.0.1:$port/api/features")
seen=$(grep -i '^x-seen-xff:' <<<"$api" | tr -d '\r' | sed 's/^[^:]*: *//')
if [ -z "$seen" ] || grep -q 6.6.6.6 <<<"$seen" || [[ "$seen" == *,* ]]; then echo "FAIL: forwarded-for reached API as '$seen'"; fail=1; fi
ready=$(curl -ks "https://127.0.0.1:$port/health/ready")
[ "$ready" = "api /health/ready" ] || { echo "FAIL: /health/ready answered '$ready' instead of the API"; fail=1; }
for base in "https://127.0.0.1:$port" "http://127.0.0.1:$traefik_port"; do
  for path in /health/live /health/ready/extra /metrics; do
    code=$(curl -ks -o "$tmp/body" -w '%{http_code}' "$base$path")
    [ "$code" = "404" ] || { echo "FAIL: $base$path returned $code, expected 404"; fail=1; }
    ! grep -q '^api ' "$tmp/body" || { echo "FAIL: $base$path reached the API"; fail=1; }
  done
done

openssl req -x509 -newkey rsa:2048 -nodes -keyout "$tmp/c.key" -out "$tmp/c.pem" -days 1 -subj /CN=agent 2>/dev/null
seen_cert() { { grep -i '^x-seen-cert:' <<<"$1" || true; } | tr -d '\r' | sed 's/^[^:]*: *//'; }
for path in /api/agent/me /hubs/agent /api/agent/tasks/11111111-1111-1111-1111-111111111111/central-upload; do
  forged=$(seen_cert "$(curl -ksi -H 'X-Client-Cert: forged' "https://127.0.0.1:$port$path")")
  [ -z "$forged" ] || { echo "FAIL: forged X-Client-Cert reached API on $path as '$forged'"; fail=1; }
  real=$(seen_cert "$(curl -ksi -H 'X-Client-Cert: forged' --cert "$tmp/c.pem" --key "$tmp/c.key" "https://127.0.0.1:$port$path")")
  [[ "$real" == *BEGIN%20CERTIFICATE* ]] && [[ "$real" != *forged* ]] || { echo "FAIL: handshake certificate not forwarded on $path: '$real'"; fail=1; }
done
dd if=/dev/zero of="$tmp/upload.bin" bs=1048576 count=2 status=none
upload_code=$(curl -ks -o /dev/null -w '%{http_code}' -X PUT --data-binary "@$tmp/upload.bin" "https://127.0.0.1:$port/api/agent/tasks/11111111-1111-1111-1111-111111111111/central-upload")
[ "$upload_code" = "200" ] || { echo "FAIL: central-upload 2 MiB PUT returned $upload_code"; fail=1; }
other_code=$(curl -ks -o /dev/null -w '%{http_code}' -X PUT --data-binary "@$tmp/upload.bin" "https://127.0.0.1:$port/api/agent/tasks/11111111-1111-1111-1111-111111111111/storage")
[ "$other_code" = "413" ] || { echo "FAIL: 2 MiB PUT outside central-upload returned $other_code, expected the default 1 MiB cap"; fail=1; }
prepare_path=/api/tenants/11111111-1111-1111-1111-111111111111/backup-artifacts/22222222-2222-2222-2222-222222222222/downloads
prepare_code=$(curl -ks -o "$tmp/body" -w '%{http_code}' --data-binary "@$tmp/upload.bin" "https://127.0.0.1:$port$prepare_path")
[ "$prepare_code" = "200" ] || { echo "FAIL: 2 MiB selection prepare returned $prepare_code"; fail=1; }
truncate -s $((12 * 1048576 + 1)) "$tmp/too-large.bin"
prepare_code=$(curl -ks -o "$tmp/body" -w '%{http_code}' --data-binary "@$tmp/too-large.bin" "https://127.0.0.1:$port$prepare_path")
[ "$prepare_code" = "413" ] && grep -qxF '{"error":"selection_too_large"}' "$tmp/body" || { echo "FAIL: oversized selection prepare did not return the JSON 413"; fail=1; }
[ "$fail" = 0 ] && echo "nginx smoke ok (api saw X-Forwarded-For=$seen)"
exit "$fail"
