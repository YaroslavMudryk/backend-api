# Команди локального середовища: ./dev.ps1 up | down | reset-db | logs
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
    }
    'logs' { docker compose logs -f api }
}
exit $LASTEXITCODE
