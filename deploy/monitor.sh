#!/bin/sh
# Моніторинг (cron — щохвилини): API /health/ready, диск, пам'ять, частка 5xx за 5 хв у журналі Caddy.
# Алерт — коли перевірка вперше провалилась і коли відновилась (без повторів щохвилини).
# Падіння всього сервера звідси не видно — для цього зовнішній монітор (README, «Моніторинг»).
set -u
. "$(dirname "$0")/lib.sh"

DISK_MAX=${MONITOR_DISK_MAX_PERCENT:-85}
MEM_MIN_MB=${MONITOR_MEM_MIN_MB:-200}
ERRORS_MAX=${MONITOR_5XX_MAX_PERCENT:-5}

# check <назва> <0|1 — провал> <опис>: шле алерт лише при зміні стану.
check() {
    state="state/monitor-$1"
    if [ "$2" = 1 ]; then
        [ -f "$state" ] || { alert "$3"; echo "$3" > "$state"; }
    elif [ -f "$state" ]; then
        alert "відновлено: $(cat "$state")"
        rm -f "$state"
    fi
}

if api_ready; then check api 0 ""; else check api 1 "API не відповідає (/health/ready)"; fi

disk=$(df -P / | awk 'END {print $(NF - 1) + 0}')
check disk "$([ "$disk" -ge "$DISK_MAX" ] && echo 1 || echo 0)" "диск заповнено на $disk%"

mem=$(awk '/MemAvailable/ {print int($2 / 1024)}' /proc/meminfo 2>/dev/null)
[ -z "$mem" ] || check memory "$([ "$mem" -lt "$MEM_MIN_MB" ] && echo 1 || echo 0)" "вільної пам'яті $mem МБ"

since=$(($(date +%s) - 300))
# Журнал Caddy — JSON на рядок: беремо "ts" (епоха) і "status".
set -- $(tail -n 20000 logs/access.log 2>/dev/null | awk -v t="$since" '
    /"http\.log\.access/ && match($0, /"ts":[0-9.]+/) && substr($0, RSTART + 5, RLENGTH - 5) + 0 >= t {
        n++
        if (match($0, /"status":[0-9]+/) && substr($0, RSTART + 9, RLENGTH - 9) + 0 >= 500) e++
    }
    END { print n + 0, e + 0 }')
total=$1 errors=$2
high=0
[ "$total" -ge 20 ] && [ $((errors * 100)) -ge $((total * ERRORS_MAX)) ] && high=1
check errors "$high" "помилок 5xx: $errors з $total запитів за 5 хв"
