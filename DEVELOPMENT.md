# Pathing Fixes: developer notes

How each part works on SPT 5.0 (IL2CPP, BepInEx 6, game 1.3.5), what was proven in game, and the known issues.
Player-facing features are in `README.md`. Pathing Fixes keeps the game's navmesh and only adds to it where it is
missing: navmesh fills (Shoreline, Woods, Interchange) and room floors (rooms behind a door, added when it unlocks).

## Layout

| Folder | What it does |
|---|---|
| `src/PathingApi.cs` | The raid navmesh's agent type (guessed before `BotsController.Init`, set by a mod that swaps the mesh) and the debug view's `DebugLines` event. |
| `src/Api` | The rest of `PathingApi` (API 2): door queries, events, no-go floor (`NoGoFloor`, shared with the debug view), path helpers, managed links (`ManagedLinks`) and area blocks (`AreaBlocks`). |
| `src/Doors` | `DoorLinks`: adds the door links a map misses. `DoorWatch`: watches every door's state for the rest of the mod. `Barriers`: cuts locked doors and shut gates out of the navmesh. `Solid`: measures the solid parts both are made from. |
| `src/Padlocks` | The 1.3 shootable padlocks, `PadlockWatcher` and the public `PadlockApi`. |
| `src/Debug` | `NavmeshView`, the in-raid wireframe. |
| `src/Fills` | `NavmeshFills`: swaps in a map's navmesh fill at raid start, after its checks pass. |
| `src/Rooms` | `RoomFloors`: per-room navmesh pieces, live while one of the room's doors is unlocked. |
| `src/Doors/DoorGaps.cs` | Links through doorways with floor on both sides but none under the door. |
| `src/Doors/DoorStrip.cs` | A strip of floor straight through a doorway whose floor stops to one side of the door. |
| `src/RaidEnd.cs` | Clears every list of map objects (doors, gates, padlocks, rooms) once the raid's world is gone. |
| `assets/fills`, `assets/rooms` | The navmesh data. The build copies them to `fills/` and `rooms/` next to the DLL. |
| `tools/navmesh` | Offline navmesh tools: collider export, Unity rebake, stock/rebake merge, Detour tile reader and stripper. |
| `tools/rooms` | `rooms.py`: builds the room floors data from a rebake. `padrooms.py`: adds rooms behind padlocked doors to it. |
| `tools/navpaint` | The fill paint tool and pipeline (gitignored for now: server paths). |
| `tools/package.py` | Builds `dist/PathingFixes-<version>/` and the release zip from a Release build. |

## Why the navmesh changes stay narrow

Door links, gates and padlocks work on the game's own navmesh. A whole-map rebaked navmesh once made a
stuck spot (Customs ditch, 2026-12-07), and every map can't be checked by hand, so a whole map's navmesh is never
swapped. Fills add floor only where the game's navmesh has holes (each painted area removable, the game's navmesh
kept if any check fails), and room floors go live only while their door is unlocked.

## Doors and gates (`src/Doors`)

Rewritten 2026-12-30, so nothing here shares its method with another navmesh mod.

- **Links.** A prefix on `BotDoorsController.RefreshData` adds a `NavMeshDoorLink` for each door that can be opened
  (works, key, breach, padlock) and has none. The game then sets those up with its own. Named `PathingFixes_Door_<n>`
  (`PathingApi.AddedDoorLinkPrefix`), and listed in the AI cells within 6 m (the game looks for a door within 5.2 m).
- **Leaf.** `DoorLinks.Measure`: from the hinge through the middle of the biggest solid part and as far again, swung to
  the other states by the angle between them. Against the maps' own links: 0.2 m off at the median (Lighthouse, Reserve).
- The maps' own links are all "asleep" (`ShallTryInteract` false: 223 of 223 on Lighthouse, 313 of 313 on Reserve) and are
  left that way. Bots open doors through them all the same.
- **State.** `DoorWatch` reads every door about four times a second and passes changes on to `Barriers`, `DoorGaps` and
  `RoomFloors`. No door method is patched.
- **Cut.** `Barriers` gives each door a box in the shape of its leaf, standing in the doorway (not where an open leaf is:
  SAIN cuts with whichever obstacle lies nearest an open leaf, and took ours). It carves while the door is locked and not
  padlocked. It must stay in the link's `Carver_Closed`: ORBIT switches that one off to route through a locked door.
- **Gates.** Anything a switch or an exfil works that is solid, person-sized and has floor under it. Looked for once the
  raid runs, asked twice a second: open when it says so or when its parts have moved 0.5 m. Reserve's bunker shutter
  (-119, -17, 171) has no navmesh within 2 m of it, so it needs no cut.

## Bot routes

Nothing is patched. The game's own `BotPathFinderCorePoints.FindPath` is a live `NavMesh.CalculatePath` that takes complete
paths only: 800 of 800 pairs the same on Lighthouse and Reserve (RaidTest `pfcheck`, 2026-12-30). An earlier build
replaced it, which only added partial paths.

## Shootable padlocks (`src/Padlocks/Padlocks.cs`)

Since 1.3, some keyless doors, crates and safes are shut with a padlock that a player shoots off. Vanilla bots
have no handling for them. `Padlocks`:
- Finds every shootable padlock behind an interactable (`TriggerBallistic` → `HandlerInteractable` →
  `WorldInteractiveObject`): doors, crates and safes.
- **Doors open only from the padlock side.** A padlocked doorway stays open in the navmesh (every other locked door
  is carved shut). A bot that reaches it from the padlock side unlocks it; this stands in for shooting the lock.
  The padlock drops and a shot sounds. A bot that reaches it from the far side is refused, and the doorway is carved
  shut for 90 s so it routes round instead of running on the spot. There is no both-sides fallback and no timed
  force-unlock.
- Doorways with no navmesh get a runtime link: one-way from the padlock side while locked, two-way once open.
  Each new link must carry a short path from the padlock side to the far side; if not, it is dropped and tried again
  (5 tries, 2 s apart), then logged as never joined. The two-way link is made 1 s after the doorway's carve lifts, so
  its ends aren't sampled while the carve may still be in the mesh. That is a safeguard: the Customs links that
  failed (Pump Station, Tamozhnya, AZS) had the wrong agent type (below).
- A doorway whose floor stops to one side of the door gets a strip of floor straight through it instead of one link
  (`DoorStrip`, 2026-12-31). Customs `door_custom_Obshezhitie_00010` (3 story dorms, outside stairs to the 2nd floor) is
  the only one so far: its single link ran at an angle and walked bots into the frame, which was first blamed on the leaf
  and got the door barred for bots (2026-12-16 to 2026-12-31). The strip must stop short of the map's own floor, or its
  link joins the map to itself. Walked 4 of 4 in and out, the first with the padlock on.
- Crates and safes open from any side.
- Each side's navmesh is looked for 1.2, 1.8, 2.4, then 3 m out from the door (2026-12-27), and floor behind a wall is
  not taken. A side with nothing is logged with the door's position and the reason.
- `PadlockApi` (public): `IsPadlocked`, `CanOpenFrom`, `All`, `TryGetDoorFrame`, `IsDoorwayBlocked`,
  `ThroughLink`, `NavAgentType`, `HasLink`. ORBIT finds it by name.

## Debug view (`src/Debug/NavmeshView.cs`)

- `NavmeshView`: draws the live navmesh round the player in raid as a wireframe: a grid line between each pair of
  neighbouring squares the navmesh covers, faint diagonals, and bright yellow lines where the walkable ground ends
  (no neighbour within 0.6 m height). SPT 5.0's game has no `NavMesh.CalculateTriangulation`, so each square of
  ground is looked down on (`Physics.RaycastNonAlloc`, hits sorted top down, up to 4 floors) and the navmesh asked
  whether it lies on that surface (`NavMesh.SamplePosition`), as Satellite's scanner does.
- The grid is fixed to world squares, so it does not slide as the player walks. It is rebuilt after the player moves
  8 m, or every 10 s (so door carves and padlocks show), and the sampling is spread over frames within 1.5 ms a frame.
- Stairs: neighbouring squares join when their heights differ by at most 0.3 m plus 1 m per metre apart (two hits
  on one square within 0.6 m are still one floor). With one 0.6 m limit, stairs showed as lone yellow squares.
- Lines: door links (red locked, yellow shut, green open), padlocks (magenta post; through link orange one-way,
  green two-way), links other mods draw through `PathingApi.DebugLines`, in the colours they choose.
- No-go floor (2026-12-07): navmesh inside a switched-on minefield or sniper zone is drawn red instead of green. The
  zones are found once per raid (`BorderZone` cast to `Minefield` or `SniperFiringZone`, ground box from `_extents`
  or the box collider, as Satellite does); each sampled square inside a box asks the game's `IsInTriggerZone`. Not
  yet seen in raid.
- Config `[Debug]`: `Draw navmesh` (off by default; F12 turns it on and off live), `Draw radius` (40 m),
  `Draw tile size` (1 m). No hotkey. Nothing is made while it is off; it is destroyed when turned off or when
  the raid ends, and one error turns it off for the session.
- Proven: Customs raid, wireframe drawn under `Hidden/Internal-Colored` with `MeshTopology.Lines` (screenshots).

## Runtime links use the map's agent type

Runtime `NavMesh.AddLink` needs the map navmesh's agent type: Customs uses 1479372276, Reserve 0. A link made for
another agent type is valid but never joins the mesh. `PathingApi.NavAgentType` holds it for every link this mod adds
(and ORBIT reads it).

- By default: the largest `NavMeshData` loaded, read in a `BotsController.Init` prefix with `Priority.First`. A
  navmesh fill reports the agent type of the game's navmesh it replaces.
- A mod that swaps the navmesh itself calls `PathingApi.SetNavAgentType` from its own prefix, which runs after this
  one. Trap (found and fixed 2026-12-04): an emptied stock mesh is as large as a swapped-in one and can report another
  type. On Customs the emptied `NavMesh-Main_Customs` says 0, the live mesh 1479372276; taking the largest mesh gave 0,
  so every Customs padlock link made with it never joined.

## API 2 (`src/Api`, 2026-12-13)

Everything is opt-in: with no mod calling it, nothing runs except the event raises (free with no subscriber) and the
no-go zone list (found when first asked; the debug view asks).

- **Doors:** `GetDoorLink` walks `BotDoorsController._navMeshDoorLinks` by door pointer. `IsAddedDoorLink` checks the
  `PathingFixes_Door_` prefix. `IsDoorwayBlocked` takes a Door (its link's closed carver
  carving), or a Switch or ExfiltrationDoor (`Barriers`).
- **Events:** `DoorLinksReady` is raised at the end of the `BotsController.Init` postfix, even when building the links
  failed (the build is now in a try/catch: before, an exception went to native code). `PadlockOpened` comes from the
  padlock watcher: opener = the bot that unlocked it from the padlock side, null when a player shot it or something
  else unlocked it. `DoorwayBlockChanged` comes from `Barriers`, only on a real change.
  A throwing handler is dropped with one warning.
- **Paths:** `NavMesh.CalculatePath`/`SamplePosition` over all areas. `NavMeshQueryFilter` is
  stripped from the interop, so a query can't name an agent type. One shared `NavMeshPath`: main thread only.
- **Links:** `ManagedLinks` uses the padlock-link recipe: ends sampled within 1 m, `PathingApi.NavAgentType`, joined
  = a complete path from start to end no longer than the gap plus 2 m, else removed and retried (5 tries, 2 s apart).
  All removed when the `GameWorld` changes. The first 20 failures a raid are logged.
- **Area blocks:** a GameObject with a carving box `NavMeshObstacle`. Each side 0.05 to 100 m.
  Destroyed on expiry, `UnblockArea` or a new `GameWorld`.
- The debug view draws API links (joined blue, pending white, failed grey) and area blocks (orange outline).

## Navmesh fills (2026-12-16, shipped 2026-12-17)

Hand-painted fills for holes in BSG's navmesh: see `tools/navpaint/README.md` (gitignored for now: server paths).
Data: `assets/fills/<map>-fill.{bundle,json}`.
Shoreline, Woods (incl. the train-depot island) and Interchange. Lighthouse left stock (east beach is behind BSG's
invisible wall); Customs and Reserve paint added no polygons, so nothing ships for them.

- Loader: `src/Fills/NavmeshFills.cs`, a `BotsController.Init` prefix. It reads `fills/<map>-fill.json` (written by
  `tools/navpaint/fillmanifest.py`) and swaps in `fills/<map>-fill.bundle` only if the game's navmesh matches the
  one the fill was made from (name, agent type, bounds) and 90 % of the recorded floor points are found; after adding
  it, 90 % of the fill's own points must be found, or it is removed again and the game's navmesh stays. Only then is
  the game's navmesh emptied. The previous raid's fill is released at the next init. Tells PathingApi the agent type in
  every case.
- Bundle traps (`tools/navmesh/tilestrip.py`, fixed 12-17): a tile's BV tree must have exactly `2 x polyCount` nodes
  (the real tree, then zero padding nodes), and the padding nodes (index 0) must not be read as polygon 0's leaf.
  Either bug leaves polygons that `SamplePosition` can't find, which stalls bots at fill/stock seams.
- Proof 12-17: FillScan of every new polygon (0 blocked), walk tests (Interchange 12/12, Woods 8/8, Shoreline 12/15:
  one painted patch unreachable, harmless), and full 20-min raids on all three (loaded in 106-132 ms, all points
  found, bots walked 0.6-2.1 km on fill, none stuck).
- Edges (2026-12-27): 1.0.0 left whole 17.92 m tiles out along the fill edges, because the merge judged "stock floor
  lost" by polygon centres and refused the tile. The merge now measures the real overlap, puts back the rebake polygons
  that cover stock floor, and lets polygons that reach into the painted hole count as new.
- Blackout Labs (`laboratory_dark`) has no navmesh of its own. `NavmeshFills.AddMissing` adds normal Labs' one (same
  building; made by `tools/navmesh/labsdark.py`), only when nothing is there, so another mod's navmesh is left alone.
  Room floors use the `laboratory` data there.

## Room floors with several doors (2026-12-27)

A room can have more than one doorway. Its floor goes in when the first door unlocks and stays while any door is
unlocked; every door has its own link. Before this, such rooms were skipped (Streets 4, Shoreline 3, Labs 2).
Test headless, 2026-12-28: Shoreline 3, 5, 6 and Streets 10, 21, 24 walked in and out. Streets 27 has no door the mod can
find and stays skipped.
Shoreline room 11 was taken out 2026-12-31: a `trigger_hurt_fire` covers its way in and every test bot died there within
seconds. No other room lies in a fire, minefield or sniper zone of its map. Check new rooms against those triggers.

Blackout Labs, same day: room 0 door 2, room 1 and room 2 door 2 walked in and out. Room 0 door 1 gets no link (a room
collider is in the way) and room 2 door 1 was not walked.

## Rooms behind padlocks (2026-12-28)

R_F listed 14 padlocked doors with no navmesh beside them. `rooms.py` misses them: the padlocked door was shut in the
rebake, so the floor behind it is joined to nothing. `padrooms.py` takes that floor from the door's position.
- Already had a room (4 + 1): Shoreline Middle_00029, East_00000; Lighthouse SwampVillage_00002, _00048; Reserve
  BLOCK_2_00001. The log now says so instead of "no navmesh".
- Added: Lighthouse rooms 11-15 (DesignStuff_00000/1/2, WaterStation_00017/9), Shoreline room 12 (sanatorium_00003).
- Left out: Lighthouse Roads_00004 (no game navmesh outside it either), Reserve Main_RTS_00004 (a 387 m2 yard, not a
  room), Reserve BLOCK_2_00000 (`padrooms.py` finds no floor behind it; not looked at further).
- Test headless, 2026-12-28: all six walked in and out. A full 20 minute Shoreline raid after that had no mod warnings or
  errors; 16 bots walked 3.7 km on added floor and none got stuck on it.

## API for other mods

- `PathingFixes.PadlockApi` (public, static): `IsPadlocked`, `CanOpenFrom`, `All`, `TryGetDoorFrame`,
  `IsDoorwayBlocked`, `ThroughLink`, `NavAgentType`, `HasLink`.
- `PathingFixes.PathingApi` (public, static). Nothing in it changes the game until your mod calls it.
  - `ApiVersion`: 2 for everything below. Check it before using anything newer than `NavAgentType`.
  - Navmesh: `NavAgentType` (use it for any `NavMesh.AddLink`), `SetNavAgentType` (for a mod that swaps the
    navmesh), `DebugLines` (draw your own links in the debug view).
  - Doors: `GetDoorLink(door)`, `IsAddedDoorLink(link)`, `AddedDoorLinkPrefix`, `IsDoorwayBlocked(door or gate)`.
  - Events: `DoorLinksReady` (with `DoorLinksBuilt`), `PadlockOpened(target, opener)`,
    `DoorwayBlockChanged(doorway, blocked)`.
  - No-go floor: `IsNoGo(position)` (inside a switched-on minefield or sniper zone), `NoGoZones()`.
  - Paths: `TryCalculatePath`, `TryCalculatePathInto` (into your own list), `SampleOnMesh`, `PathLength`.
  - Links: `AddLink(start, end, twoWay, width, owner)` returns a handle. Pathing Fixes snaps the ends to the
    navmesh, uses the right agent type, checks the link joins and retries it, draws it in the debug view and removes
    it at raid end. Also `RemoveLink`, `LinkState`.
  - Area blocks: `BlockArea(center, size, yawDegrees, seconds, owner)` cuts a box out of the navmesh for a while.
    Also `UnblockArea`, `IsAreaBlocked`.

Find them by name (`Type.GetType("PathingFixes.PathingApi, PathingFixes")`) so your mod still runs without Pathing
Fixes. No method is overloaded, so `GetMethod(name)` finds each one. Subscribe to an event with
`GetEvent(name).AddEventHandler(null, handler)`. Call everything from the main thread.

## Doorways with no floor under the door (2026-12-28)

R_F named 5 doors that stay unconnected after unlocking, and 1 that isn't blocked while locked:
- Lighthouse SwampVillage_00045 and SummerHotel_00003: the game's navmesh has floor on
  both sides and a 0.7-1.2 m gap under the door. `DoorGaps` adds a two-way link there while the door isn't locked. It looks at
  one door per frame, only those in its `Proven` list, and skips one that is already joined, has a wall or another locked leaf in the way, belongs to
  a room floor, or has no floor straight out on both sides. Offline count of doors with such a gap: about 150 on 9 maps
  (Streets not counted).
- Laboratory Medical_corridor_floor_1_00036: a closed 7.4 m2 room without floor, now `laboratory-room-9` (`padrooms.py`).
- woods_combined_00007: left alone. It leads out of the train-depot island onto ground that has no navmesh on purpose.
- Lighthouse Chalet_00014 (not blocked while locked): a padlocked door. Those stay open in the navmesh by design, with a
  one-way link from the padlock side.
- Lighthouse SummerHotel_000324: no link. An earlier note read it as `_00032`, which isn't a door on the map. Not looked at further.
- Tested 2026-12-30 (`pf17`): bots walked through SwampVillage_00045 and SummerHotel_00003 both ways. That build still linked every
  doorway that passed the checks (10 on Streets, 8 on Lighthouse, 5 on Labs), and on Streets a bot walked on the spot for 2.5
  minutes at door_CIty_SE_02_Nikitskaya_2_00000, with another held up at door_City_SW_01_A_Primorskiy_44_00000. The checks only look
  for something solid at 0.5 and 1.3 m, so a low obstacle gets past them. Since then only doors walked by a bot are linked.
- The two `pf16` logs (2026-12-28) are named Lighthouse and laboratory_dark but hold Customs raids. They prove nothing about those maps.
