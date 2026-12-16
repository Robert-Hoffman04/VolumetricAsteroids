#!/bin/sh
# launch-test.sh stock|retooled [test words]: run that test instance (under KSPShipyard's 7000 MB GPU guard), wait for
# the dev driver's result, then close only that KSP. Test words default to "survey" (see devdriver/DevTest.cs).
# LIMIT = time limit in seconds, QUIET = stall seconds; FULLMODS / ODPT / BURST / EXTRA see tools/prepare-instance.sh.
# Thin wrapper over the shared harness (../kspharness).
case "${1:-}" in
  stock|retooled) inst=$1; shift ;;
  *) echo "usage: launch-test.sh stock|retooled [test words]" >&2; exit 2 ;;
esac
H="$(dirname "$0")/../../kspharness/kspt"
words="${*:-survey}"
# Tests that need a test-only recipe switch its .cfg.off on for this run and always back off afterwards,
# so they never run silently without it: planetocean [Kerbin] -> PlanetOceanTest[Kerbin].cfg,
# planetcave -> PlanetCaveTest.cfg.
D="$(dirname "$0")/../deploy/GameData/VolumetricAsteroidsDev"
cfg=
case "$words" in
  "planetocean Kerbin"*) cfg=PlanetOceanTestKerbin ;;
  planetocean*) cfg=PlanetOceanTest ;;
  planetcave*) cfg=PlanetCaveTest ;;
esac
if [ -n "$cfg" ]; then
  [ -f "$D/$cfg.cfg.off" ] || { echo "launch-test: $D/$cfg.cfg.off missing" >&2; exit 2; }
  mv "$D/$cfg.cfg.off" "$D/$cfg.cfg"
  trap 'mv "$D/$cfg.cfg" "$D/$cfg.cfg.off"' EXIT INT TERM
fi
"$H" -m "$(dirname "$0")/.." launch "$inst" ${LIMIT:+--timeout "$LIMIT"} ${QUIET:+--quiet "$QUIET"} --test "$words"
