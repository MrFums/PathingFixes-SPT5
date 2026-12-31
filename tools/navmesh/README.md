# Navmesh tools

Scripts for rebaking a map's navmesh outside the game. The added rooms and areas are cut out of these bakes.

You need Unity 2022.3, and Python with `UnityPy` (1.25 or newer) and `numpy`. Set these first:

- `SPT_ROOT`: your SPT 5.0 folder
- `NAVPILOT_WORK`: an empty folder to work in
- `UNITY`: the Unity editor exe
- `PYTHON`: your Python, if it isn't `python`

Then, for Shoreline:

```
bash run_map.sh shoreline shorline shoreline_AI Shoreline
```

That's the bundle id, the scene folder (the game really spells it `shorline`), the AI scene and the map id.

It runs these in order:

1. `mapinfo.py` finds the map's levels and bake settings
2. `export.py` gets the colliders, without doors, loot and the map border
3. `bake.sh` bakes them in Unity with `NavPilotBake.cs`
4. `merge2.py` merges the bake with the game's navmesh. It writes a few versions, the rooms use `n_full`

The rest:

- `comp.py` reads navmesh tiles and finds which parts are connected
- `tilestrip.py` cuts a tile down to the polygons you want. The BV tree needs exactly 2 nodes per polygon, with the leaf boxes copied from the original. Get it wrong and `SamplePosition` can't find some of the floor
- `vaultcand.py` finds navmesh edges
- `labsdark.py` makes the Blackout Labs navmesh from the normal Labs one
