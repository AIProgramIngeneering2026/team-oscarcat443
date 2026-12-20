#!/usr/bin/env bash
set -euo pipefail

root=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
scratch=$(mktemp -d)
old_db=oscar-p7-old-$$
new_db=oscar-p7-new-$$
old_port=${OLD_POSTGRES_PORT:-15471}
new_port=${NEW_POSTGRES_PORT:-15472}
old_url=http://127.0.0.1:${OLD_API_PORT:-17871}
new_url=http://127.0.0.1:${NEW_API_PORT:-17872}

cleanup() {
    if [[ -n ${old_api_pid:-} ]]; then kill "$old_api_pid" 2>/dev/null || true; fi
    if [[ -n ${new_api_pid:-} ]]; then kill "$new_api_pid" 2>/dev/null || true; fi
    docker rm -fv "$old_db" "$new_db" >/dev/null 2>&1 || true
    rm -rf "$scratch"
}
trap cleanup EXIT

export POSTGRES_PASSWORD=$(openssl rand -hex 24)
export Access__ReporterToken=$(openssl rand -hex 24)
export Access__OperatorToken=$(openssl rand -hex 24)
git clone -q --origin source --no-checkout "$root" "$scratch/old"
git -C "$scratch/old" checkout -q --detach c153788

start_db() {
    docker run -d --name "$1" -e POSTGRES_PASSWORD -e POSTGRES_USER=oscar -e POSTGRES_DB=oscar \
        -p "127.0.0.1:$2:5432" postgres:17 >/dev/null
    for attempt in {1..30}; do
        if docker exec "$1" pg_isready -h 127.0.0.1 -U oscar -d oscar >/dev/null; then return; fi
        sleep 1
    done
    return 1
}

start_db "$old_db" "$old_port"
start_db "$new_db" "$new_port"
dotnet build "$scratch/old/src/Oscar.Sla.Api" >&2
dotnet build "$root/src/Oscar.Sla.Api" >&2

ConnectionStrings__Postgres="Host=127.0.0.1;Port=$old_port;Database=oscar;Username=oscar;Password=$POSTGRES_PASSWORD" \
    dotnet "$scratch/old/src/Oscar.Sla.Api/bin/Debug/net10.0/Oscar.Sla.Api.dll" --urls "$old_url" >"$scratch/old-api.log" 2>&1 &
old_api_pid=$!
auth="Authorization: Bearer $Access__ReporterToken"
curl -fsS --retry 20 --retry-connrefused --retry-delay 1 -H "$auth" "$old_url/openapi/v1.json" >/dev/null

created=$(curl -fsS -o "$scratch/created.json" -w '%{http_code}' \
    -H "$auth" -H 'Idempotency-Key: demo-p7' -H 'Content-Type: application/json' \
    -d '{"title":"Demo migration","description":"Synthetic incident","category":"network","priority":"high"}' \
    "$old_url/jobs")
[[ $created == 201 ]]
job_id=$(jq -er .id "$scratch/created.json")
echo "old POST /jobs -> HTTP $created, job_id=$job_id"

docker exec "$old_db" pg_dump -U oscar -d oscar --format=custom >"$scratch/demo.dump"
docker exec -i "$new_db" pg_restore -U oscar -d oscar --exit-on-error --single-transaction <"$scratch/demo.dump"
ConnectionStrings__Postgres="Host=127.0.0.1;Port=$new_port;Database=oscar;Username=oscar;Password=$POSTGRES_PASSWORD" \
    dotnet "$root/src/Oscar.Sla.Api/bin/Debug/net10.0/Oscar.Sla.Api.dll" --urls "$new_url" >"$scratch/new-api.log" 2>&1 &
new_api_pid=$!

probe() {
    curl -sS -w ' HTTP %{http_code}' "$new_url/health/$1"
}

expect_probe() {
    local response
    response=$(probe "$1")
    printf '%s: %s\n' "$1" "$response"
    [[ $response == "$2" ]]
}

wait_until_ready() {
    local response
    for attempt in {1..30}; do
        if response=$(probe ready 2>/dev/null) && [[ $response == '{"status":"ready"} HTTP 200' ]]; then
            printf 'ready: %s\n' "$response"
            return
        fi
        sleep 1
    done
    expect_probe ready '{"status":"ready"} HTTP 200'
}

wait_until_ready
restored=$(curl -fsS -H "$auth" -w '%{http_code}' "$new_url/jobs/$job_id" -o "$scratch/restored.json")
[[ $restored == 200 ]]
echo "new GET /jobs/$job_id -> HTTP $restored"
jq -ec --arg id "$job_id" 'select(.id == $id and .state == "OPEN" and .title == "Demo migration") | {id,title,state}' \
    "$scratch/restored.json"
docker exec "$new_db" psql -U oscar -d oscar -Atc 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1'

echo "API pid before PostgreSQL stop: $new_api_pid"
docker stop "$new_db" >/dev/null
expect_probe ready '{"status":"not_ready"} HTTP 503'
expect_probe live '{"status":"alive"} HTTP 200'
docker start "$new_db" >/dev/null
wait_until_ready
kill -0 "$new_api_pid"
echo "API pid after PostgreSQL restart: $new_api_pid"
