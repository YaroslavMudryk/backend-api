#!/usr/bin/env sh
# Повна локальна перевірка: ./check.sh  (те саме, що ./check.ps1; його ж викличе CI у задачі 9.6)
# restore → Release-збірка (попередження = помилки) → unit- та інтеграційні тести (Testcontainers, потрібен Docker)
# → образ API. Тести також перевіряють, що міграції актуальні й openapi.json відповідає коду.
set -e
cd "$(dirname "$0")"
started=$(date +%s)

step() {
  name=$1; shift
  echo "==> $name"
  "$@" || { code=$?; echo "FAILED: $name"; exit $code; }
}

step restore dotnet restore ModeSync.slnx
step build dotnet build ModeSync.slnx -c Release --no-restore
step tests dotnet test --solution ModeSync.slnx -c Release --no-build
step "docker image" docker build -t modesync-api:check .

echo "OK in $(( $(date +%s) - started ))s"
