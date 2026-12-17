#!/bin/sh
# Відновлення робочої БД з копії: ./restore.sh backups/<файл>.dump
# Зупиняє API, перед відновленням робить ще одну копію поточного стану (backups/before-restore-*), потім запускає API.
set -eu
. "$(dirname "$0")/lib.sh"

file=${1:?usage: ./restore.sh backups/<file>.dump}
[ -f "$file" ] || { echo "Немає файлу $file" >&2; exit 1; }
printf 'Замінити робочу БД вмістом %s? Напиши yes: ' "$file"
read -r answer
[ "$answer" = yes ] || exit 1

./backup.sh before-restore
compose stop api
compose exec -T postgres sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --clean --if-exists --no-owner --exit-on-error' < "$file"
compose start api
wait_ready 120 && echo "Відновлено з $file" || { alert "API не піднявся після відновлення з $file"; exit 1; }
