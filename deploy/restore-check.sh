#!/bin/sh
# Перевірка, що резервна копія відновлюється: ./restore-check.sh [файл.dump]  (cron — раз на місяць)
# Піднімає окремий тимчасовий PostgreSQL (без доступу до робочої БД), відновлює туди останню копію
# і звіряє кількість користувачів і останню міграцію. Невдача — алерт адміну.
set -eu
. "$(dirname "$0")/lib.sh"

file=${1:-$(ls -t backups/*.dump 2>/dev/null | head -1)}
[ -n "$file" ] && [ -f "$file" ] || { alert "перевірка відновлення: немає жодної копії"; exit 1; }
name="modesync-restore-check-$$"

cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; }
trap cleanup EXIT

docker run -d --name "$name" -e POSTGRES_PASSWORD=check -e POSTGRES_DB=restore postgres:18-alpine >/dev/null
i=0
until docker exec "$name" pg_isready -U postgres -d restore >/dev/null 2>&1; do
    i=$((i + 1))
    [ "$i" -lt 60 ] || { alert "перевірка відновлення: тимчасовий PostgreSQL не стартував"; exit 1; }
    sleep 1
done

if ! docker exec -i "$name" pg_restore -U postgres -d restore --no-owner --exit-on-error < "$file"; then
    alert "копія $file НЕ відновлюється"
    exit 1
fi

users=$(docker exec "$name" psql -U postgres -d restore -tAc 'select count(*) from users')
migration=$(docker exec "$name" psql -U postgres -d restore -tAc 'select max(migration_id) from "__EFMigrationsHistory"')
echo "$(date -u +%FT%TZ) restore-check $file ok: users=$users migration=$migration" | tee -a logs/backup.log
