#!/usr/bin/env bash
# Build, then fill deploy/GameData, which both test instances map.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
host() { if command -v flatpak-spawn >/dev/null 2>&1; then flatpak-spawn --host --directory=/ "$@"; else "$@"; fi; }
running=$(host sh -c 'for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\0" "\n" </proc/$p/environ 2>/dev/null | grep -F "$1" || true; done' _ "$REPO/instances/")
[ -z "$running" ] || { echo "deploy.sh: a test instance is running; quit it first." >&2; exit 1; }
"$REPO/tools/build.sh"
G="$REPO/deploy/GameData"
# The planet test configs (*.cfg.off, renamed to .cfg to switch one on) live only here; keep them.
KEEP="$(mktemp -d)"; trap 'rm -rf "$KEEP"' EXIT
find "$G/VolumetricAsteroidsDev" -maxdepth 1 -type f \( -name '*.cfg.off' -o -name '*Test*.cfg' \) -exec cp {} "$KEEP/" \; 2>/dev/null || true
rm -rf "$G/VolumetricAsteroids" "$G/VolumetricAsteroidsDev"
mkdir -p "$G/VolumetricAsteroidsDev/Plugins"
cp "$KEEP"/* "$G/VolumetricAsteroidsDev/" 2>/dev/null || true
cp -r "$REPO/GameData/VolumetricAsteroids" "$G/"
cp "$REPO/devdriver/DevRecipes.cfg" "$G/VolumetricAsteroidsDev/"
find "$G" -name .gitkeep -delete
cp "$REPO/devdriver/bin/stock/Release/VolumetricAsteroidsDev.dll" "$G/VolumetricAsteroidsDev/Plugins/"
# BURSTSPIKE=1: also the Burst spike (needs KSPBurst in the run: EXTRA="KSPBurst-Lite KSPBurst")
if [ -n "${BURSTSPIKE:-}" ]; then
  dotnet build "$REPO/burstspike/VABurstSpike.csproj" -c Release -nologo -v quiet -p:KspTarget=stock
  cp "$REPO/burstspike/bin/stock/Release/VABurstSpike.dll" "$G/VolumetricAsteroidsDev/Plugins/"
fi
echo "Deployed to $G"
