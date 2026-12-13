#!/usr/bin/env bash
# Unit tests, the shipping build (against stock KSP), then a compile check against KSP Retooled.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
command -v dotnet >/dev/null 2>&1 || export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
PLUGIN="$REPO/src/VolumetricAsteroids/VolumetricAsteroids.csproj"
DRIVER="$REPO/devdriver/VolumetricAsteroidsDev.csproj"
dotnet test "$REPO/tests/VolumetricAsteroids.Core.Tests" -c Release -nologo -v quiet
dotnet build "$PLUGIN" -c Release -nologo -v quiet -p:KspTarget=stock
dotnet build "$PLUGIN" -c Release -nologo -v quiet -p:KspTarget=retooled
# the test driver is built like the plugin, but only tools/deploy.sh picks it up
dotnet build "$DRIVER" -c Release -nologo -v quiet -p:KspTarget=stock
dotnet build "$DRIVER" -c Release -nologo -v quiet -p:KspTarget=retooled
# Burst kernels: loaded by KSP only when KSPBurst is installed
dotnet build "$REPO/src/VolumetricAsteroids.Burst/VolumetricAsteroids.Burst.csproj" -c Release -nologo -v quiet -p:KspTarget=stock
cp "$REPO"/src/VolumetricAsteroids/bin/stock/Release/VolumetricAsteroids{,.Core}.dll \
   "$REPO/src/VolumetricAsteroids.Burst/bin/stock/Release/VolumetricAsteroids.Burst.dll" \
   "$REPO/GameData/VolumetricAsteroids/Plugins/"
echo "Built. Shipping DLLs are in GameData/VolumetricAsteroids/Plugins"
