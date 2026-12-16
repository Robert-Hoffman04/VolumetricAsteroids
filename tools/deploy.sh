#!/bin/sh
# Build (tools/build.sh), then fill deploy/GameData, which both test instances map; keeps local *.cfg.off / *Test*.cfg
# planet test configs. BURSTSPIKE=1 also deploys the Burst spike. Thin wrapper over the shared harness (../kspharness).
exec "$(dirname "$0")/../../kspharness/kspt" -m "$(dirname "$0")/.." deploy "$@"
