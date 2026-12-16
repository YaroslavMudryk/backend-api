# Повна локальна перевірка: ./check.ps1  (те саме, що ./check.sh; його ж викличе CI у задачі 9.6)
# restore → Release-збірка (попередження = помилки) → unit- та інтеграційні тести (Testcontainers, потрібен Docker)
# → образ API. Тести також перевіряють, що міграції актуальні й openapi.json відповідає коду.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$started = Get-Date

function Invoke-Step([string] $name, [scriptblock] $command) {
    Write-Host "==> $name" -ForegroundColor Cyan
    & $command
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FAILED: $name" -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

Invoke-Step 'restore' { dotnet restore ModeSync.slnx }
Invoke-Step 'build' { dotnet build ModeSync.slnx -c Release --no-restore }
Invoke-Step 'tests' { dotnet test --solution ModeSync.slnx -c Release --no-build }
Invoke-Step 'docker image' { docker build -t modesync-api:check . }

Write-Host ("OK in {0:mm\:ss}" -f ((Get-Date) - $started)) -ForegroundColor Green
