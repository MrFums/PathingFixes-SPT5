#!/bin/bash
# usage: bake.sh <map> <bin> <center x,y,z> <size x,y,z> [voxel]
# Creates the NavPilot Unity project on first run; bakes at idle priority on 4 cores.
set -u
U="$UNITY"; W="$NAVPILOT_WORK"; P="$W/NavPilot"; HERE="$(cd "$(dirname "$0")" && pwd)"
if [ ! -d "$P/Assets" ]; then
  timeout 1800 "$U" -batchmode -nographics -createProject "$P" -quit -logFile "$W/create.log"
  echo "create exit $?"
fi
mkdir -p "$P/Assets/Editor"; cp "$HERE/NavPilotBake.cs" "$P/Assets/Editor/"
export NAVPILOT_IN="$2" NAVPILOT_MAP="$1" NAVPILOT_OUT="$W/out" NAVPILOT_CENTER="$3" NAVPILOT_SIZE="$4" NAVPILOT_VOXEL="${5:-0.07}" NAVPILOT_WORKERS=3
"$U" -batchmode -nographics -projectPath "$P" -executeMethod NavPilotBake.Run -quit -logFile "$W/bake-$1.log" &
UP=$!
sleep 20
powershell.exe -NoProfile -Command "Get-Process Unity -ErrorAction SilentlyContinue | ForEach-Object { \$_.PriorityClass='Idle'; \$_.ProcessorAffinity=15 }; Get-Process Unity | Select-Object Id,PriorityClass,ProcessorAffinity | Format-Table -HideTableHeaders"
wait $UP; echo "bake exit $?"
tail -6 "$W/out/$1-bake.log" 2>/dev/null
grep -m3 "error CS\|Exception" "$W/bake-$1.log" | cut -c1-300
