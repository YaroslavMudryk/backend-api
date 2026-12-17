#!/bin/sh
# Резервна копія PostgreSQL: ./backup.sh [мітка]  (cron — щодня, див. crontab.example)
# Формат pg_dump custom (стиснутий, відновлюється pg_restore). Зберігаються BACKUP_KEEP_DAYS днів (типово 14).
# Копія поза сервером: BACKUP_RCLONE_REMOTE (наприклад b2:modesync-backups) — rclone копіює файл туди.
set -eu
. "$(dirname "$0")/lib.sh"

label=${1:-daily}
file="backups/$label-$(date -u +%Y%m%d-%H%M%S).dump"

if ! compose exec -T postgres sh -c 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc' > "$file.part"; then
    rm -f "$file.part"
    alert "резервна копія БД не вдалася"
    exit 1
fi
mv "$file.part" "$file"
echo "$(date -u +%FT%TZ) backup $file $(wc -c < "$file") bytes" | tee -a logs/backup.log

if [ -n "${BACKUP_RCLONE_REMOTE:-}" ]; then
    rclone copy "$file" "$BACKUP_RCLONE_REMOTE" || alert "копія $file не завантажилась у $BACKUP_RCLONE_REMOTE"
fi

find backups -name '*.dump' -mtime +"${BACKUP_KEEP_DAYS:-14}" -delete
