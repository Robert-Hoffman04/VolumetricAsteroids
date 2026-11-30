#!/usr/bin/env bash
# Unit tests, the shipping build (against stock KSP), then a compile check against KSP Retooled.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
command -v dotnet >/dev/null 2>&1 || export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
PLUGIN="$REPO/src/VolumetricAsteroids/VolumetricAsteroids.csproj"
dotnet test "$REPO/tests/VolumetricAsteroids.Core.Tests" -nologo -v quiet
dotnet build "$PLUGIN" -c Release -nologo -v quiet -p:KspTarget=stock
dotnet build "$PLUGIN" -c Release -nologo -v quiet -p:KspTarget=retooled
cp "$REPO"/src/VolumetricAsteroids/bin/stock/Release/VolumetricAsteroids{,.Core}.dll \
   "$REPO/GameData/VolumetricAsteroids/Plugins/"
echo "Built. Shipping DLLs are in GameData/VolumetricAsteroids/Plugins"
