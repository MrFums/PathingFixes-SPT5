# Dev notes

How the mod works and what to watch out for if you change it. Player stuff is in the [README](README.md).

It keeps the game's navmesh and adds to it. I don't swap a whole map for a rebaked one. I tried that on Customs and it gave bots a new spot to get stuck in.

## Building

The command is in the [README](README.md#building). You can put your SPT path in `spt-path.txt` instead of typing it, it's gitignored. `python tools/package.py --build` builds and makes the zip in `dist`.

## Where things are

- `src/Doors`: door links, and cutting locked doors and shut gates out of the navmesh
- `src/Padlocks`: the 1.3 padlocks and `PadlockApi`
- `src/Fills`: loads the added areas
- `src/Rooms`: adds a room's floor when its door is unlocked
- `src/Floors`: adds stairs, hallways and roofs that have no door
- `src/Api`, `src/PathingApi.cs`: the API
- `src/Debug`: `Draw navmesh`
- `assets`: the navmesh data, copied next to the DLL
- `tools/navmesh`, `tools/rooms`: scripts that make that data. The one I paint the big areas with isn't in the repo.

## Doors

Bots need a `NavMeshDoorLink` to use a door and a lot of doors don't have one. `DoorLinks` adds the missing ones before `BotDoorsController.RefreshData`, and the game sets them up like its own. Their names start with `PathingFixes_Door_`.

`DoorWatch` checks every door about 4 times a second. No door methods are patched.

`Barriers` cuts locked doors out of the navmesh with a box the shape of the door. That box has to stay in the link's `Carver_Closed`, because other mods switch it off there to send a bot through a locked door.

Gates work the same way. Anything a switch or an exfil opens counts, if it's solid, person sized and has navmesh under it.

Some doorways have floor on both sides and a gap under the door. `DoorGaps` links those, but only the ones in its `Proven` list. I tried doing it for every door and bots got stuck on Streets. Walk a bot through a door before you add it.

`DoorStrip` is for doorways where the floor stops to one side of the door. A straight link sends the bot into the frame, so it gets a thin strip of floor instead. Only the outside stairs door at 3 story dorms uses it. The strip has to end before the map's own floor or the links join the wrong bit.

## Padlocks

Bots in the base game don't do anything with padlocks.

- A padlocked door isn't cut out like other locked doors. It gets a one-way link from the padlock side, then a two-way one after it's opened.
- A bot that gets there from the padlock side opens it.
- From the wrong side it's refused, and the doorway is blocked for 90 seconds so the bot goes another way.
- Crates and safes open from any side.

If a link doesn't join it's retried 5 times, 2 seconds apart, then logged.

## Added areas

`NavmeshFills` loads `fills/<map>-fill.bundle` in a `BotsController.Init` prefix. The bundle has the game's navmesh in it plus the new parts, so the game's one is emptied after.

It only loads if the game's navmesh is the one it was made from: same name, agent type and bounds, and 90% of the saved points are still there. Then 90% of its own points have to be found too. If anything fails you keep the game's navmesh.

Blackout Labs has no navmesh, so it gets a copy of the normal Labs one if nothing else has added one.

## Rooms

Each room has its own small bundle. It goes in when the first of its doors is unlocked and comes out if they're all locked again.

Check new rooms for fires, minefields and sniper zones. One on Shoreline had a fire right inside the way in and killed every bot, so I took it out.

## Added floors

For stairs, hallways and roofs the navmesh misses with no door in front. `AddedFloors` builds them at raid start from `floors/<map>-floors.json`, in the file's order, so a floor can join on to one before it. A new one only needs an entry in that file.

- `checks`: spots that must still be at that height, or the floor is skipped
- `flats`, `ramps`: where the middle of a bot can go, so keep them clear of walls
- `links`: joins to the floor around it, `oneWay` if bots can only go from `from` to `to`
- `routes`: tested after it's added. If a `required` one never works the floor is taken out again. `max` fails a route that's only a detour

The resort's numbers come from raycasting the building on a 0.25 m grid in raid.

## Agent types

Runtime links need the same agent type as the map's navmesh, and it isn't the same on every map. Customs is 1479372276 and Reserve is 0. Use the wrong one and `NavMesh.AddLink` says it's fine, but the link never joins.

Use `PathingApi.NavAgentType`. It comes from the biggest navmesh loaded. If your mod swaps the navmesh, call `SetNavAgentType` after, because the emptied old one still counts as the biggest and can have a different type.

## Draw navmesh

`NavMesh.CalculateTriangulation` isn't in the 5.0 game, so this raycasts down on a grid and asks `NavMesh.SamplePosition` for each square. It's redone every 10 seconds or after you've moved 8 m.

- Green is navmesh, yellow is where it ends, red is a minefield or sniper zone
- Door links are red when locked, yellow when shut, green when open
- Padlocks are a magenta post, with an orange link when it's one-way and green when it's two-way
- Links from the API are blue, white while they're trying and grey if they failed. Blocked areas are orange

## API for other mods

The full list is in the [README](README.md#api).

- Check `ApiVersion` first. Version 1 only had `NavAgentType`, `SetNavAgentType`, `DebugLines` and `PadlockApi`.
- Call everything from the main thread.
- No method has overloads, so `GetMethod(name)` always finds the right one. For events use `GetEvent(name).AddEventHandler(null, handler)`.
- If your event handler throws, it's removed and a warning is logged.
- `DoorLinksReady` fires once a raid after `BotsController.Init`. If your mod loads late, check `DoorLinksBuilt`.
- `TryCalculatePath` is true for partial paths too. Check `complete`.
- `GetDoorLink` goes through the whole list, so keep the result.
- `IsDoorwayBlocked` is false for a door that's shut but not locked, bots open those. It's also false for a padlocked one, use `PadlockApi.CanOpenFrom`.
- `AddLink` and `BlockArea` return a handle, or 0 if refused. `owner` is your mod's name for the log.
- `AddLink` moves both ends onto the navmesh if it's within 1 m, and retries like the padlock links. A width of 0 means 0.6 m.
- `BlockArea` sides can be 0.05 to 100 m. With 0 seconds it stays until you call `UnblockArea` or the raid ends.
- `ThroughLink` returns 1 for one-way, 2 for two-way, 0 for no link and -1 for no navmesh.
