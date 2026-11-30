#!/usr/bin/env bash
# Build, then fill deploy/GameData, which both test instances map.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
host() { if command -v flatpak-spawn >/dev/null 2>&1; then flatpak-spawn --host --directory=/ "$@"; else "$@"; fi; }
running=$(host sh -c 'for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\0" "\n" </proc/$p/environ 2>/dev/null | grep -F "$1" || true; done' _ "$REPO/instances/")
[ -z "$running" ] || { echo "deploy.sh: a test instance is running; quit it first." >&2; exit 1; }
"$REPO/tools/build.sh"
G="$REPO/deploy/GameData"
rm -rf "$G/VolumetricAsteroids" "$G/VolumetricAsteroidsDev"
mkdir -p "$G/VolumetricAsteroidsDev/Plugins"
cp -r "$REPO/GameData/VolumetricAsteroids" "$G/"
cp "$REPO/devdriver/DevRecipes.cfg" "$G/VolumetricAsteroidsDev/"
find "$G" -name .gitkeep -delete
cp "$REPO/devdriver/bin/stock/Release/VolumetricAsteroidsDev.dll" "$G/VolumetricAsteroidsDev/Plugins/"
echo "Deployed to $G"
