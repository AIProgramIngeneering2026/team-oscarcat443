#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
if [[ ! -e .env ]]; then
    umask 077
    password=$(openssl rand -hex 24)
    reporter=$(openssl rand -hex 24)
    operator=$(openssl rand -hex 24)
    (
        set -o noclobber
        cat .env.example
        printf 'POSTGRES_PASSWORD=%s\nREPORTER_TOKEN=%s\nOPERATOR_TOKEN=%s\n' "$password" "$reporter" "$operator"
    ) > .env
fi

exec docker compose up --build --wait "$@"
