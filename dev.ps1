# Команди локального середовища: ./dev.ps1 up | down | reset-db (чиста БД + демо-дані) | logs
param([Parameter(Mandatory)][ValidateSet('up', 'down', 'reset-db', 'logs')][string]$Command)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

switch ($Command) {
    'up' { docker compose up -d --build --wait }
    'down' { docker compose down }
    'reset-db' {
        docker compose rm --stop --force postgres
        docker volume rm --force modesync_pgdata
        docker compose up -d --wait postgres
        # API при старті застосує міграції й заново заповнить демо-дані
        if (docker compose ps -q api) { docker compose restart api }
    }
    'logs' { docker compose logs -f api }
}
exit $LASTEXITCODE
