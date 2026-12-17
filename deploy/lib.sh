# Спільне для скриптів розгортання: docker compose з секретами (.env) і версією релізу (release.env), сповіщення адміну.
# shellcheck shell=sh

cd "$(dirname "$0")" || exit 1
[ -f .env ] || { echo "Немає deploy/.env — скопіюй .env.example і заповни" >&2; exit 1; }
set -a
. ./.env
set +a
mkdir -p state backups logs

compose() {
    if [ -f release.env ]; then
        docker compose --env-file .env --env-file release.env "$@"
    else
        docker compose --env-file .env "$@"
    fi
}

# Повідомлення адміну: Telegram-бот (ALERT_TELEGRAM_BOT_TOKEN + ALERT_TELEGRAM_CHAT_ID) і/або вебхук (ALERT_WEBHOOK_URL,
# POST {"text": ...}); без них — лише в журнал. Помилка відправки не зупиняє скрипт.
alert() {
    text="ModeSync ${DOMAIN:-}: $1"
    echo "$(date -u +%FT%TZ) ALERT $text" | tee -a logs/alerts.log >&2
    if [ -n "${ALERT_TELEGRAM_BOT_TOKEN:-}" ] && [ -n "${ALERT_TELEGRAM_CHAT_ID:-}" ]; then
        curl -fsS -m 10 "https://api.telegram.org/bot${ALERT_TELEGRAM_BOT_TOKEN}/sendMessage" \
            --data-urlencode "chat_id=${ALERT_TELEGRAM_CHAT_ID}" --data-urlencode "text=$text" >/dev/null || true
    fi
    if [ -n "${ALERT_WEBHOOK_URL:-}" ]; then
        printf '{"text":"%s"}' "$(printf '%s' "$text" | sed 's/\\/\\\\/g; s/"/\\"/g')" |
            curl -fsS -m 10 -H 'Content-Type: application/json' -d @- "$ALERT_WEBHOOK_URL" >/dev/null || true
    fi
}

# API живий і бачить БД та Redis: /health/ready зсередини мережі (з контейнера edge з Caddy, у ньому є wget).
api_ready() {
    compose exec -T edge wget -q -T 5 -O /dev/null http://api:8080/health/ready 2>/dev/null
}

wait_ready() {
    deadline=$(($(date +%s) + ${1:-120}))
    while [ "$(date +%s)" -lt "$deadline" ]; do
        api_ready && return 0
        sleep 2
    done
    return 1
}
