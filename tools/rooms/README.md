# Room tools

These make the files in `assets/rooms`. You need a bake from [tools/navmesh](../navmesh/README.md) first, and Python with `UnityPy`.

```
SPT_ROOT=<SPT folder> python rooms.py <map> <level> <n_full bundle> <out folder> --bundles
```

`<level>` is the map's AI level:

| Map | Level |
| --- | --- |
| bigmap | 4 |
| shoreline | 24 |
| woods | 42 |
| interchange | 66 |
| laboratory | 113 |
| rezervbase | 136 |
| lighthouse | 184 |
| tarkovstreets | 212 |
| sandbox | 508 |
| factory4_day | 536 |

A room is kept if it has loose loot, is 300 m² or smaller, is no more than 5 m from its lowest to highest floor, and has 1 to 3 doorways up to 3.2 m wide with the game's navmesh on the other side. The json says why the others were dropped.

`rooms.py` can't find rooms behind a padlock, because the door is shut in the bake. `padrooms.py` does those from a list of door positions, and needs `shapely` too. How to run it is at the top of the file.
