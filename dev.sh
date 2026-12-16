#!/usr/bin/env sh
# Команди локального / dev-середовища: ./dev.sh up | down | reset-db | logs
set -e
cd "$(dirname "$0")"

case "$1" in
  up) docker compose up -d --build --wait ;;
  down) docker compose down ;;
  reset-db)
    docker compose rm --stop --force postgres
    docker volume rm --force modesync_pgdata
    docker compose up -d --wait postgres ;;
  logs) docker compose logs -f api ;;
  *) echo "usage: $0 up|down|reset-db|logs"; exit 1 ;;
esac
