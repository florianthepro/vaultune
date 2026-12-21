#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
command -v dotnet >/dev/null || { echo 'BLOCKED: .NET SDK 10 required'; exit 2; }
command -v docker >/dev/null || { echo 'BLOCKED: Docker required'; exit 2; }
work="$(mktemp -d)"
name="vaultune-smoke-$$"
cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; rm -rf "$work"; }
trap cleanup EXIT
mkdir -p "$work/config/plugins/Vaultune_0.1.0.0" "$work/cache"
dotnet publish Vaultune/Vaultune.csproj -c Release -o "$work/config/plugins/Vaultune_0.1.0.0"
test -s "$work/config/plugins/Vaultune_0.1.0.0/Jellyfin.Plugin.Vaultune.dll"
docker run -d --name "$name" -v "$work/config:/config" -v "$work/cache:/cache" jellyfin/jellyfin:12.4 >/dev/null
for i in $(seq 1 90); do
  logs="$(docker logs "$name" 2>&1 || true)"
  if printf '%s' "$logs" | grep -Eiq 'Loaded plugin: Vaultune|Loaded plugin Vaultune'; then
    if printf '%s' "$logs" | grep -Eiq 'Vaultune.*(error|failed|exception)|failed.*Vaultune'; then
      echo 'FAIL: Vaultune errors detected during startup'; exit 1
    fi
    echo 'PASS: Jellyfin 12.4 loaded Vaultune'; exit 0
  fi
  if ! docker inspect -f '{{.State.Running}}' "$name" 2>/dev/null | grep -qx true; then
    echo 'FAIL: Jellyfin container stopped before loading plugin'; exit 1
  fi
  sleep 2
done
echo 'FAIL: Vaultune load not confirmed in Jellyfin 12.4 startup logs'
exit 1
