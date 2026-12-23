# Navmesh tools

Offline navmesh tools behind Pathing Fixes' navmesh fills (`tools/navpaint`) and room floors (`tools/rooms`):
read the map's 1.3.5 colliders, rebake the navmesh in Unity, merge the rebake with the stock navmesh tile by tile,
and read or strip Detour tiles inside Unity `NavMeshData`.

## Needs
- `SPT_ROOT`: the SPT 5.0 game folder.
- `NAVPILOT_WORK`: a work folder (a Unity project `NavPilot` is created in it on the first bake).
- `PYTHON`: Python with UnityPy 1.25+ and numpy. `UNITY`: the Unity 2022.3 editor executable.

## Rebake one map
    bash run_map.sh <bundle id> <scene folder> <AI scene> [report map id]
    # e.g. bash run_map.sh shoreline shorline shoreline_AI Shoreline

1. `mapinfo.py`: scene levels, NavMeshSurface volume and layer mask, the stock bake settings.
2. `export.py`: every collider, NavMeshModifier and NavMeshModifierVolume from the level files into a binary
   source list. Leaves out the LevelBorder layer (29), door leaves and loot objects.
3. `bake.sh` + `NavPilotBake.cs`: bakes with the stock agent settings, builds the bundle.
4. `merge2.py` (+ `comp.py`, `tilestrip.py`, `doorways.json`): stock clone plus variants `n_main5`, `n_main1`,
   `n_loot`, `n_clean5`, `n_full`. `tools/rooms/rooms.py` cuts the room floors out of `n_full`.

## Libraries
- `comp.py`: Detour tile reader, connected areas per file.
- `tilestrip.py`: keeps only chosen polygons of a tile. The BV tree must keep Unity's layout: exactly
  `2 x polyCount` nodes, real leaf boxes copied, never recomputed (see `DEVELOPMENT.md`, navmesh fills).
- `vaultcand.py`: navmesh border edges and tile helpers (used by `tools/rooms` and `tools/navpaint/paintprep.py`).

The other tools find this folder through `NAVTOOLS`, or by default at `tools/navmesh` in this repo.
