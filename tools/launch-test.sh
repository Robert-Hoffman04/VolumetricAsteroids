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
set -- ${LIMIT:+--timeout "$LIMIT"} ${QUIET:+--quiet "$QUIET"} --test "${*:-survey}"
exec "$H" -m "$(dirname "$0")/.." launch "$inst" "$@"
