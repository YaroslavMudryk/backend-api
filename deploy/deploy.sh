#!/bin/sh
# Розгортання версії: ./deploy.sh 1.0.0
# 1) резервна копія БД перед релізом; 2) нові образи API і вебу з тегом; 3) очікування /health/ready;
# 4) якщо API не піднявся за 2 хв — автоматичний відкат на попередню версію.
# Відкат вручну: ./rollback.sh. Без завантаження образів (локальна перевірка): PULL=0 ./deploy.sh 1.0.0
set -eu
. "$(dirname "$0")/lib.sh"

tag=${1:?usage: ./deploy.sh <version>}
mode=${2:-deploy}
previous=$(sed -n 's/^API_TAG=//p' release.env 2>/dev/null || true)
started=$(date +%s)

# Перший реліз — ще нема чого копіювати.
[ "$mode" = rollback ] || [ -z "$previous" ] || ./backup.sh "pre-$tag"

printf 'API_TAG=%s\nWEB_TAG=%s\n' "$tag" "$tag" > release.env.next
mv release.env.next release.env
[ "${PULL:-1}" = 0 ] || compose pull api web
# Образу нема або контейнер не створився — це теж невдалий реліз (старий контейнер міг лишитись і відповідати).
if compose up -d --remove-orphans && wait_ready 120; then
    [ -z "$previous" ] || [ "$previous" = "$tag" ] || echo "$previous" > state/previous
    echo "$(date -u +%FT%TZ) $mode $tag ok in $(($(date +%s) - started))s" | tee -a logs/deploy.log
    exit 0
fi

echo "$(date -u +%FT%TZ) $mode $tag failed" | tee -a logs/deploy.log
if [ "$mode" != rollback ] && [ -n "$previous" ]; then
    alert "реліз $tag не піднявся, відкат на $previous"
    "$0" "$previous" rollback
fi
exit 1
