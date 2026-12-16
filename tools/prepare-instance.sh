#!/usr/bin/env bash
# kspharness 'prepare' hook: per-run extra mappings appended to the fresh instance.toml (moved from launch-test.sh).
#   FULLMODS=1 (MODLIST, EXCLUDE), ODPT=1, BURST=0, EXTRA="Deferred Scatterer": see the comments below.
# Env from the harness: KSPT_INSTANCE_DIR, KSPT_PROJECTS.
set -u
I="$KSPT_INSTANCE_DIR"; PROJECTS="$KSPT_PROJECTS"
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
true
