# Pathing Fixes: developer notes

How each part works on SPT 5.0 (IL2CPP, BepInEx 6, game 1.3.5), what was proven in game, and the known issues.
Player-facing features are in `README.md`. Pathing Fixes keeps the game's navmesh and only adds to it where it is
missing: navmesh fills (Shoreline, Woods, Interchange) and room floors (rooms behind a door, added when it unlocks).

## Layout

| Folder | What it does |
|---|---|
| `src/PathingApi.cs` | The raid navmesh's agent type (guessed before `BotsController.Init`, set by a mod that swaps the mesh) and the debug view's `DebugLines` event. |
| `src/Api` | The rest of `PathingApi` (API 2): door queries, events, no-go floor (`NoGoFloor`, shared with the debug view), path helpers, managed links (`ManagedLinks`) and area blocks (`AreaBlocks`). |
| `src/Doors` | `Doorways`: one per door; its bot link, and the cut in the navmesh while it is locked. `Gates`: switch and exfil gates cut the navmesh until they open. |
| `src/Paths` | `LiveRoutes`: bot route requests answered by the same query as `PathingApi`. |
| `src/Padlocks` | The 1.3 shootable padlocks, `PadlockWatcher` and the public `PadlockApi`. |
| `src/Debug` | `NavmeshView`, the in-raid wireframe. |
| `src/Fills` | `NavmeshFills`: swaps in a map's navmesh fill at raid start, after its checks pass. |
| `src/Rooms` | `RoomFloors`: per-room navmesh pieces, live while the room's door is unlocked. |
| `assets/fills`, `assets/rooms` | The navmesh data. The build copies them to `fills/` and `rooms/` next to the DLL. |
| `tools/navmesh` | Offline navmesh tools: collider export, Unity rebake, stock/rebake merge, Detour tile reader and stripper. |
| `tools/rooms` | `rooms.py`: builds the room floors data from a rebake. |
| `tools/navpaint` | The fill paint tool and pipeline (gitignored for now: server paths). |
| `tools/package.py` | Builds `dist/PathingFixes-<version>/` and the release zip from a Release build. |

## Why the navmesh changes stay narrow

Door links, gates, padlocks and live paths work on the game's own navmesh. A whole-map rebaked navmesh once made a
stuck spot (Customs ditch, 2026-12-07), and every map can't be checked by hand, so a whole map's navmesh is never
swapped. Fills add floor only where the game's navmesh has holes (each painted area removable, the game's navmesh
kept if any check fails), and room floors go live only while their door is unlocked.

## Doorways and gates (`src/Doors`)

- Right after `BotsController.Init`, every door gets a `Doorway`: the map's link if it has one, otherwise a new
  `NavMeshDoorLink` when somebody can open the door (key, breach, padlock, or not locked and working).
- A new link's spans use the leaf's real width, read from its biggest solid collider. The game's names read backwards:
  the "Open" span is the doorway with the leaf shut.
- A new link is listed in every AI cell within 8 m of the door (3 m up and down), asked by position.
- The cut follows one rule: locked and not padlocked. It is applied at raid start and from the door's own state event.
- A fixed `NavMeshObstacle` on a door is switched off, since the doorway's cut takes over.
- New links are named `PathingFixes_Door_<n>` (`PathingApi.AddedDoorLinkPrefix`).
- `Gates` gives switch gates and exfil gates box obstacles of their own, turned with the gate, and asks each gate twice
  a second whether it is open. Solid parts under 1 m high or 0.8 m wide are ignored on switches (levers).

## Live-navmesh paths (`src/Paths`)

`BotPathFinderCorePoints.FindPath` is answered with `NavMesh.CalculatePath` (all areas). A partial path counts as
found; only an invalid one fails. On SPT 5.0 the corners are an out `Il2CppStructArray<Vector3>`.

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
- Crates and safes open from any side.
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
  carving), or a Switch or ExfiltrationDoor (`Gates`).
- **Events:** `DoorLinksReady` is raised at the end of the `BotsController.Init` postfix, even when building the links
  failed (the build is now in a try/catch: before, an exception went to native code). `PadlockOpened` comes from the
  padlock watcher: opener = the bot that unlocked it from the padlock side, null when a player shot it or something
  else unlocked it. `DoorwayBlockChanged` comes from `Doorways`, `Padlocks.Block` and the gate blockers, only on a real change.
  A throwing handler is dropped with one warning.
- **Paths:** `NavMesh.CalculatePath`/`SamplePosition` over all areas, shared with `LiveRoutes`. `NavMeshQueryFilter` is
  stripped from the interop, so a query can't name an agent type. One shared `NavMeshPath`: main thread only.
- **Links:** `ManagedLinks` uses the padlock-link recipe: ends sampled within 1 m, `PathingApi.NavAgentType`, joined
  = a complete path from start to end no longer than the gap plus 2 m, else removed and retried (5 tries, 2 s apart).
  All removed when the `GameWorld` changes. The first 20 failures a raid are logged.
- **Area blocks:** a GameObject with a carving box `NavMeshObstacle`. Each side 0.05 to 100 m.
  Destroyed on expiry, `UnblockArea` or a new `GameWorld`.
- The debug view draws API links (joined blue, pending white, failed grey) and area blocks (orange outline).

## Navmesh fills (2026-12-16, shipped 2026-12-17)

Hand-painted fills for holes in BSG's navmesh: see `tools/navpaint/README.md` (gitignored for now: server paths).
Data: `assets/fills/<map>-navmesh.{bundle,json}`.
Shoreline, Woods (incl. the train-depot island) and Interchange. Lighthouse left stock (east beach is behind BSG's
invisible wall); Customs and Reserve paint added no polygons, so nothing ships for them.

- Loader: `src/Fills/NavmeshFills.cs`, a `BotsController.Init` prefix. It reads `fills/<map>-navmesh.json` (written by
  `tools/navpaint/fillmanifest.py`) and swaps in `fills/<map>-navmesh.bundle` only if the game's navmesh matches the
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
