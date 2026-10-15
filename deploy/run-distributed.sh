#!/usr/bin/env bash
# Распределённый режим без Docker: каждая роль - отдельный процесс dotnet со своим профилем
# из AspectService.API/Properties/launchSettings.json. Журналы процессов - в deploy/logs.
# Остановка всех процессов - Ctrl+C.
set -euo pipefail

cd "$(dirname "$0")/.."
LOGS=deploy/logs
mkdir -p "$LOGS"

dotnet build AspectService.API --configuration Debug

PIDS=()
start() {
  local profile=$1
  dotnet run --project AspectService.API --no-build --launch-profile "distributed-$profile" \
    > "$LOGS/$profile.log" 2>&1 &
  PIDS+=($!)
  echo "запущен $profile (журнал $LOGS/$profile.log)"
}

trap 'echo "остановка..."; kill "${PIDS[@]}" 2>/dev/null; wait' INT TERM

# Брокер запускается первым; остальные узлы сами переподключаются, если он ещё не готов.
start broker
sleep 2
for profile in history devices modbus-gateway twin-pump-01 twin-pump-02 twin-station-01 gateway; do
  start "$profile"
done

echo
echo "API-шлюз и Swagger: http://localhost:5266/swagger"
echo "Узлы системы:       http://localhost:5266/api/nodes"
wait
