#!/bin/bash
# usage: run_map.sh <bundle map id> <scene folder> <AI scene> [report map id]   env SKIP_SCENES=a,b
# export (LevelBorder off) -> bake (idle, 4 cores) -> component-aware merge into $NAVPILOT_WORK/merged2
# env: SPT_ROOT (SPT 5.0 game folder), NAVPILOT_WORK (work folder), PYTHON (python with UnityPy), UNITY (Unity 2022.3 editor exe)
set -u
cd "$(dirname "$0")"; PY="${PYTHON:-python}"; GD="$SPT_ROOT/EscapeFromTarkov_Data"; W="$NAVPILOT_WORK"
M=$1; info=$($PY mapinfo.py "$2" "$3"); echo "$info" | grep "^#\|AILEVEL\|MASK" | head -4
eval "$(echo "$info" | grep -v '^#' | grep -m1 '^MASK'; echo "$info" | grep '^LEVELS\|^VOXEL\|^AILEVEL\|^AGENT' | tail -n +1)"
MASK=$(printf '0x%08X' $(( MASK & ~(1<<29) ))); export MASK CENTER SIZE
$PY export.py "pl_$M" $LEVELS 2>&1 | tail -1 | cut -c1-160
mv "pl_$M.bin" "$W/"
NAVPILOT_AGENT="$AGENT" bash ./bake.sh "pl_$M" "$W/pl_$M.bin" "$CENTER" "$SIZE" "$VOXEL" 2>&1 | grep "navmesh:\|FAIL\|exit [1-9]" | cut -c1-160
REPORT_MAP="${4:-$M}" $PY merge2.py "$GD/sharedassets$AILEVEL.assets" "$W/out/pl_$M-navmesh.bundle" "$W/merged2" "$M" 2>&1 | tail -4
