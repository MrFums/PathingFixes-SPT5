# Room floors data

`rooms.py` builds `rooms/<map>-rooms.json` and `rooms/<map>-room-<n>.bundle` for Pathing Fixes' room floors.

    SPT_ROOT=<SPT 5.0 folder> python rooms.py <map> <stock AI level index> <rebake n_full bundle> <out dir> --bundles

- Needs: Python with UnityPy 1.25+, and `tools/navmesh` in this repo (or `NAVTOOLS` pointing at it).
- The rebake (`<map>-navmesh.n_full.bundle`) comes from the rebake pipeline in `tools/navmesh` (`tools/navmesh/README.md`).
- Stock AI level indexes on 1.3.5: bigmap 4, shoreline 24, woods 42, interchange 66, laboratory 113,
  rezervbase 136, lighthouse 184, tarkovstreets 212, sandbox 508, factory4_day 536.
- A room is kept if all of these hold:
  - it has loose loot;
  - its area is at most 300 m²;
  - its height span is at most 5 m;
  - it has 1-3 doorways, each at most 3.2 m wide, with stock floor on the far side.
  The runtime uses single-doorway rooms only.
- Each gate gives the link's `in` and `out` points; each room gives a `goal` (the floor spot nearest its loot).
