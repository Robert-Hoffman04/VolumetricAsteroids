#!/bin/sh
# kspharness deploy 'after' hook. BURSTSPIKE=1: also the Burst spike (needs KSPBurst in the run: EXTRA="KSPBurst-Lite KSPBurst").
[ -n "${BURSTSPIKE:-}" ] || exit 0
set -e
REPO="$(cd "$(dirname "$0")/.." && pwd)"
dotnet build "$REPO/burstspike/VABurstSpike.csproj" -c Release -nologo -v quiet -p:KspTarget=stock
cp "$REPO/burstspike/bin/stock/Release/VABurstSpike.dll" "$REPO/deploy/GameData/VolumetricAsteroidsDev/Plugins/"
