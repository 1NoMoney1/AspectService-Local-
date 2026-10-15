# Распределённый режим без Docker: каждая роль - отдельный процесс dotnet в своём окне,
# со своим профилем из AspectService.API/Properties/launchSettings.json.
# Чтобы остановить узел, закройте его окно (или нажмите Ctrl+C в нём).
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

dotnet build AspectService.API --configuration Debug
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

function Start-Node([string]$profile) {
    Start-Process dotnet -ArgumentList "run --project AspectService.API --no-build --launch-profile distributed-$profile" `
        -WorkingDirectory (Get-Location) | Out-Null
    Write-Host "запущен $profile"
}

# Брокер запускается первым; остальные узлы сами переподключаются, если он ещё не готов.
Start-Node "broker"
Start-Sleep -Seconds 2
foreach ($profile in "history", "devices", "modbus-gateway", "twin-pump-01", "twin-pump-02", "twin-station-01", "gateway") {
    Start-Node $profile
}

Write-Host ""
Write-Host "API-шлюз и Swagger: http://localhost:5266/swagger"
Write-Host "Узлы системы:       http://localhost:5266/api/nodes"
