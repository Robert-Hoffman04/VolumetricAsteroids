#!/usr/bin/env bash
# launch-test.sh stock|retooled [test words]: run that test instance under KSPShipyard's watchdog (7000 MB GPU limit),
# wait for the dev driver's result, then close only that KSP. Never launches anything else.
# The test words tell the dev driver what to run (default "survey"; see devdriver/DevTest.cs). LIMIT = time limit in seconds.
set -u
LIMIT="${LIMIT:-540}"
case "${1:-}" in
  stock) NAME=volasteroids-dev ;;
  retooled) NAME=volasteroids-retooled ;;
  *) echo "usage: launch-test.sh stock|retooled" >&2; exit 2 ;;
esac
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
I="$REPO/instances/$NAME"
PROJECTS="$(dirname "$REPO")"
KSPVFS="$PROJECTS/KSPLauncher/graphical-launcher-test-v2/kspvfs/target/debug/kspvfs"
WATCHDOG="$PROJECTS/KSPShipyard/tools/watchdog.sh"
MATCH="$I/"
RUN="$REPO/runs/$(date +%Y%m%d-%H%M%S)-$1"
U="$I/game"; L="$U/KSP.log"; T="$U/volasteroids-trace.txt"
host() { if command -v flatpak-spawn >/dev/null 2>&1; then flatpak-spawn --host --directory=/ "$@"; else "$@"; fi; }
ours() { host sh -c 'for p in $(pgrep -f "[K]SP_x64.exe"); do tr "\0" "\n" </proc/$p/environ 2>/dev/null | grep -qF "$1" && echo $p; done' _ "$MATCH"; }
[ -z "$(ours)" ] || { echo "$NAME already running" >&2; exit 1; }
mkdir -p "$RUN" "$U" "$I/prefix"
cp "$REPO/tools/instances/$NAME.toml" "$I/instance.toml"
# kspvfs leaves an empty file in the writable layer as the mount point of every single-file mapping
# (ModuleManager.4.3.0.dll, 999_Scale_Redist.dll), and a mod mapped only for one run (FULLMODS, e.g.
# PromisedWorlds/PromisedWorlds.dll) leaves a tree of them. Once that mapping is gone, KSP reads the
# 0-byte DLL, Version.Parse throws and no plugin loads. Delete them at any depth; kspvfs makes the
# mount points of current mappings again when it maps them. Empty .cfg leftovers only make load errors.
find "$I/game/GameData" \( -name '*.dll' -o -name '*.cfg' \) -type f -size 0 -print -delete 2>/dev/null
# FULLMODS=1: also every mod the with-mod instance enables, for this run only (not what this instance already maps); EXCLUDE="Deferred ..." leaves those out
rm -f "$I/mods.lock.json"
if [ -n "${FULLMODS:-}" ]; then
  python3 - "$PROJECTS/KSPLauncher/graphical-launcher-test-v2/data/instances/with-mod/mods.lock.json" "$I/instance.toml" "$I/mods.lock.json" <<'EOF'
import json, re, sys
lock = json.load(open(sys.argv[1]))
have = set(re.findall(r'target = "([^"]+)"', open(sys.argv[2]).read()))
import os
only = set(os.environ.get("MODLIST", "").split())
skip = set(os.environ.get("EXCLUDE", "").split())
lock["mods"] = [m for m in lock["mods"] if m.get("enabled") and not any(x["target"] in have for x in m["mappings"]) and (not only or m["identifier"] in only) and m["identifier"] not in skip]
json.dump(lock, open(sys.argv[3], "w"), indent=1)
print("full mod set:", len(lock["mods"]), "mods")
EOF
fi
# ODPT=1 (or FULLMODS): with-mod's on-demand part textures, which keeps many parts' (and Parallax runs') textures within video memory
if [ -n "${FULLMODS:-}${ODPT:-}" ]; then
  printf '\n[[mappings]]\nsource = "%s"\ntarget = "GameData/OnDemandPartTextures"\nreadonly = true\n' "$PROJECTS/KSPOnDemandTextures/deploy/GameData/OnDemandPartTextures" >>"$I/instance.toml"
fi
# KSPBurst (a dependency): the plugins (KSPBurst-Lite) with the compiler archive (KSPBurst) mapped into the same folder.
# Both games; BURST=0 runs without it (the managed fallback).
if [ "${BURST:-1}" != 0 ]; then
  printf '\n[[mappings]]\nsource = "${MOD}/KSPBurst-Lite/v1.7.4.15/content/GameData/000_KSPBurst"\ntarget = "GameData/000_KSPBurst"\nreadonly = true\n' >>"$I/instance.toml"
  printf '\n[[mappings]]\nsource = "${MOD}/KSPBurst/v1.7.4.11/content/GameData/000_KSPBurst/com.unity.burst@1.7.4.zip"\ntarget = "GameData/000_KSPBurst/com.unity.burst@1.7.4.zip"\nreadonly = true\n' >>"$I/instance.toml"
fi
# EXTRA="Deferred Scatterer": also map those mods from the launcher's mod store, read-only, for this run only
STORE="$PROJECTS/KSPLauncher/graphical-launcher-test-v2/data/mod"
# each from with-mod's lock when it has the mod (its own mapping paths), else from the store's content/ folder
for mod in ${EXTRA:-}; do
  python3 - "$PROJECTS/KSPLauncher/graphical-launcher-test-v2/data/instances/with-mod/mods.lock.json" "$mod" >>"$I/instance.toml" <<'PY' && continue
import json, sys
m = [x for x in json.load(open(sys.argv[1]))["mods"] if x["identifier"] == sys.argv[2]]
if not m: sys.exit(1)
for x in m[0]["mappings"]:
    print('\n[[mappings]]\nsource = "${MOD}/%s"\ntarget = "%s"\nreadonly = true' % (x["source"], x["target"]))
PY
  ver=$(cd "$STORE/$mod" && ls -d */ | tr -d / | sort -V | tail -1)
  gd=$(find "$STORE/$mod/$ver/content" -maxdepth 3 -type d -name GameData | head -1)
  if [ -n "$gd" ]; then
    rel="${gd#$STORE/}"
    for d in "$gd"/*; do
      [ -e "$d" ] || continue
      bn="$(basename "$d")"
      # Shared container folders (001_DuckweedUtils, PromisedWorlds) hold per-mod subfolders: map children to avoid duplicate targets
      if [ -d "$d" ] && { [ "$bn" = "001_DuckweedUtils" ] || [ "$bn" = "PromisedWorlds" ]; }; then
        for sub in "$d"/*; do
          [ -e "$sub" ] || continue
          sbn="$(basename "$sub")"
          if [ -d "$sub" ] && [ "$sbn" = "_Systems" ]; then
            for ssub in "$sub"/*; do
              [ -e "$ssub" ] || continue
              ssbn="$(basename "$ssub")"
              printf '\n[[mappings]]\nsource = "${MOD}/%s/%s/%s/%s"\ntarget = "GameData/%s/%s/%s"\nreadonly = true\n' "$rel" "$bn" "$sbn" "$ssbn" "$bn" "$sbn" "$ssbn" >>"$I/instance.toml"
            done
          else
            printf '\n[[mappings]]\nsource = "${MOD}/%s/%s/%s"\ntarget = "GameData/%s/%s"\nreadonly = true\n' "$rel" "$bn" "$sbn" "$bn" "$sbn" >>"$I/instance.toml"
          fi
        done
      else
        printf '\n[[mappings]]\nsource = "${MOD}/%s/%s"\ntarget = "GameData/%s"\nreadonly = true\n' "$rel" "$bn" "$bn" >>"$I/instance.toml"
      fi
    done
  fi
done
[ -f "$U/settings.cfg" ] || cp "$REPO/tools/instances/settings.cfg" "$U/"
rm -f "$L" "$T" "$U"/volasteroids-*.png "$U"/volasteroids-*.ppm "$U"/volasteroids-mouth-dump.txt
echo "${*:2}" | sed 's/^$/survey/' >"$U/volasteroids-test.txt"
# Always closes the game, whatever ends this script.
close() { local p; for p in $(ours); do host kill "$p"; done; sleep 5; for p in $(ours); do host kill -9 "$p"; done; }
trap close EXIT; trap 'exit 130' INT TERM HUP
host env KSP_INSTANCE_MATCH="$MATCH" setsid "$WATCHDOG" "$RUN/watchdog.log" 7000 2500 $((LIMIT + 360)) >/dev/null 2>&1 &
host setsid "$KSPVFS" "$I/instance.toml" >"$RUN/launch.out" 2>&1 &
start=$(date +%s); last=-1; grow=$start; why=""
while :; do
  now=$(date +%s)
  grep -q "^RESULT" "$T" 2>/dev/null && break # KSP buffers KSP.log, the driver's trace file isn't
  # the Burst kernels' assembly is skipped by design when KSPBurst isn't installed
  grep -a "Assembly 'VolumetricAsteroids.*missing" "$L" 2>/dev/null | grep -qv "'VolumetricAsteroidsBurst' is missing" && { why="PLUGIN DID NOT LOAD"; break; }
  size=$(cat "$L" "$T" 2>/dev/null | wc -c)
  [ "$size" = "$last" ] || { last=$size; grow=$now; }
  [ $((now - grow)) -ge "${QUIET:-120}" ] && { why="STALLED: log quiet for ${QUIET:-120} s"; break; } # Proton's first start is quiet for long
  [ $((now - start)) -ge "$LIMIT" ] && { why="TIME LIMIT $LIMIT s"; break; }
  [ $((now - start)) -ge 90 ] && [ -z "$(ours)" ] && { why="KSP died"; break; }
  sleep 3
done
# The driver quits KSP after its result, which flushes KSP.log.
[ -n "$why" ] || for _ in $(seq 10); do [ -z "$(ours)" ] && break; sleep 3; done
close
cp "$L" "$T" "$RUN/" 2>/dev/null
mv "$U"/volasteroids-*.png "$U"/volasteroids-*.ppm "$U"/volasteroids-mouth-dump.txt "$RUN/" 2>/dev/null
echo "run folder runs/$(basename "$RUN")"
tail -1 "$RUN/watchdog.log"; tail -3 "$RUN/launch.out"
[ -z "$why" ] || { echo "$why"; exit 1; }
bad=0
grep -aE "\[VolumetricAsteroids\] loaded" "$RUN/KSP.log" || { echo "FAIL no version line"; bad=1; }
grep -aE "Assembly 'VolumetricAsteroids[^']*'.*(missing|failed)|(Load|MissingMethod|MissingField)Exception\b" "$RUN/KSP.log" | grep -av "\] Patch [A-Za-z]* applied" | grep -av "'VolumetricAsteroidsBurst' is missing" | grep -av "newer than the game's .* may fail with MissingMethodException" && { echo "FAIL load error"; bad=1; }
echo "exceptions logged: $(grep -acE '^\[EXC|^\[ERR' "$RUN/KSP.log")"
grep -E "^(ok|FAIL|NOTE|RESULT)" "$T"
grep -q "^RESULT PASS" "$T" || bad=1
exit $bad
