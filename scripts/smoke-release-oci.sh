#!/usr/bin/env bash
set -euo pipefail
archive=$1
expected_arch=$2
expected_digest=$3
expected_sha=$4
case "$expected_arch:$(uname -m)" in
  amd64:x86_64|arm64:aarch64) ;;
  *) echo "native architecture mismatch" >&2; exit 1 ;;
esac
temp="$(mktemp -d)"
name="merconiq-smoke-${GITHUB_RUN_ID:-local}-${GITHUB_RUN_ATTEMPT:-1}"
cleanup() {
  docker rm -f "$name-web" "$name-db" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
  rm -rf "$temp"
}
trap cleanup EXIT
tar -xf "$archive" -C "$temp"
readarray -t platform < <(python3 - "$temp" "$expected_arch" "$expected_digest" "$expected_sha" <<'PY'
import hashlib, json, pathlib, re, sys
root, arch, digest, source = sys.argv[1:]
root = pathlib.Path(root)
def blob(digest):
    assert re.fullmatch(r'sha256:[a-f0-9]{64}', digest)
    raw = (root / 'blobs' / 'sha256' / digest.split(':')[1]).read_bytes()
    assert 'sha256:' + hashlib.sha256(raw).hexdigest() == digest
    return json.loads(raw)
top = json.loads((root / 'index.json').read_bytes())['manifests']
assert len(top) == 1 and top[0]['digest'] == digest, 'unexpected OCI index'
assert top[0].get('annotations', {}).get('org.opencontainers.image.ref.name') == 'sha-' + source, 'unexpected OCI archive tag'
items = blob(digest)['manifests']
children = [i for i in items if i.get('platform', {}).get('os') == 'linux']
assert sorted(i['platform']['architecture'] for i in children) == ['amd64', 'arm64']
item, = [i for i in children if i['platform']['architecture'] == arch]
config_digest = blob(item['digest'])['config']['digest']
config = blob(config_digest)
assert (config['os'], config['architecture']) == ('linux', arch)
assert config['config']['Labels']['org.opencontainers.image.revision'] == source
assert config['config']['User'] == 'app'
assert 'Forecasting__Implementation=managed-moving-average' in config['config']['Env']
attestations = [i for i in items if i.get('annotations', {}).get('vnd.docker.reference.digest') == item['digest']]
predicates = {
    a.get('annotations', {}).get('in-toto.io/predicate-type', '')
    for ref in attestations for a in blob(ref['digest']).get('layers', [])
}
assert any('slsa.dev/provenance' in predicate for predicate in predicates), 'missing provenance'
assert any('spdx.dev/Document' in predicate for predicate in predicates), 'missing SBOM'
print(item['digest'])
print(config_digest)
PY
)
[[ ${#platform[@]} == 2 ]]
skopeo --override-os linux --override-arch "$expected_arch" copy "oci-archive:$archive" "docker-daemon:$name:local"
[[ "$(docker image inspect "$name:local" --format '{{.Id}}')" == "${platform[1]}" ]]
# Per-run disposable fixture values; never use CI or service credentials here.
db_password=$(openssl rand -hex 24)
jwt_secret=$(openssl rand -hex 32)
docker network create "$name" >/dev/null
docker run -d --name "$name-db" --network "$name" --network-alias db \
  -e "POSTGRES_DB=InventoryDB" -e "POSTGRES_PASSWORD=$db_password" postgres:16-alpine >/dev/null
for _ in {1..60}; do
  if docker exec "$name-db" pg_isready -h 127.0.0.1 -U postgres -d InventoryDB; then break; fi
  sleep 1
done
docker exec "$name-db" pg_isready -h 127.0.0.1 -U postgres -d InventoryDB
docker run -d --name "$name-web" --network "$name" -p 127.0.0.1::8080 \
  -e ASPNETCORE_ENVIRONMENT=Production -e DISABLE_HTTPS=true \
  -e "ConnectionStrings__DefaultConnection=Host=db;Database=InventoryDB;Username=postgres;Password=$db_password" \
  -e "JwtSettings__Secret=$jwt_secret" "$name:local" >/dev/null
address=$(docker port "$name-web" 8080/tcp)
for _ in {1..60}; do
  if [[ "$(curl -fsS --max-time 3 "http://$address/health" 2>/dev/null)" == Healthy ]]; then
    printf 'Exact platform image healthy: %s %s\n' "$expected_arch" "${platform[0]}"
    exit 0
  fi
  sleep 1
done
printf '%s\n' 'Exact image did not become healthy; container logs withheld to avoid exposing credentials.' >&2
exit 1
