# Pathing Fixes

The navmesh on post 1.0 is mostly fine as BSG actually did a good job with it this time around. However, there are a few gaps which are mostly exposed by mods that send bots further into the map; this mod aims to fix that.

![Added navmesh on Shoreline, Woods and Interchange](imageExamples/added-navmesh.webp)

*Green is the game's navmesh, blue is what the mod adds.*

The navmesh is what bots walk on. If a spot doesn't have any, they can't go there. In SPT 5.0 it's missing from a lot of locked rooms and from big parts of Shoreline, Woods and Interchange. Some doors also stay blocked for bots after they've been unlocked.

This doesn't send bots anywhere by itself. If it's the only bot mod you run you probably won't notice much.

## What it does

- Adds navmesh to the big empty areas on Shoreline, Woods and Interchange.
- Adds navmesh to just over 100 rooms, mostly locked ones. A room gets it when its door is unlocked.
- Adds navmesh to the stairs, 2nd floor and roof of the resort's east wing on Shoreline.
- Gives Blackout Labs the navmesh from normal Labs, as it has none. Skipped if another mod already added one.
- Bots can path through doors once they're unlocked. Locked doors and shut gates block them.
- Bots can open padlocked doors, from the side the padlock is on. They don't aim at it, the padlock drops and you hear a shot.

A few rooms still don't work. Spawns, loot and combat aren't touched.

If a game update changes the navmesh on Shoreline, Woods or Interchange, the added areas on that map switch off until I update the mod.

## Install

Client only, no server part. Extract the zip into your SPT folder. To update, extract over the old one.

With Fika, everyone needs it, headless included.

## Settings

Press F12 in game. With Fika, the host or headless settings are the ones that count.

| Setting | What it does |
| --- | --- |
| Navmesh fills | The added areas, all of them or per map. Next raid. |
| Room floors | The added rooms. Next raid. |
| Added floors | The added stairs, hallways and roofs. Next raid. |
| Draw navmesh | Shows the navmesh around you. Off by default, costs some FPS. |
| Draw radius, Draw tile size | How far and how fine it draws. |

## API

For mod makers. None of it does anything until you call it.

`PathingFixes.PathingApi`:

```csharp
int ApiVersion                                  // 2 right now

// minefields and sniper zones (not fires or barbed wire)
bool IsNoGo(Vector3 position)                   // in one that's switched on
BorderZone[] NoGoZones()                        // all of them, check zone.enabled

// paths
bool TryCalculatePath(Vector3 from, Vector3 to, out Vector3[] corners, out bool complete)
bool TryCalculatePathInto(Vector3 from, Vector3 to, List<Vector3> corners, out bool complete)
bool SampleOnMesh(Vector3 position, float radius, out Vector3 onMesh)
float PathLength(IReadOnlyList<Vector3> corners)

// doors and gates
bool IsDoorwayBlocked(MonoBehaviour doorway)    // Door, Switch or ExfiltrationDoor
NavMeshDoorLink GetDoorLink(WorldInteractiveObject door)
bool IsAddedDoorLink(NavMeshDoorLink link)      // true if this mod made it
string AddedDoorLinkPrefix
bool DoorLinksBuilt

// your own links, removed at raid end
int AddLink(Vector3 start, Vector3 end, bool twoWay, float width, string owner)
bool RemoveLink(int handle)
int LinkState(int handle)                       // 2 joined, 1 trying, -1 failed, 0 unknown

// cut a box out of the navmesh
int BlockArea(Vector3 center, Vector3 size, float yawDegrees, float seconds, string owner)
bool UnblockArea(int handle)
bool IsAreaBlocked(int handle)

// if you call NavMesh.AddLink yourself, or swap the navmesh
int NavAgentType
void SetNavAgentType(int agentType)

// events
Action DoorLinksReady
Action<WorldInteractiveObject, Player> PadlockOpened    // the bot, or null
Action<MonoBehaviour, bool> DoorwayBlockChanged
Action<Vector3, float, LineSink> DebugLines             // draw in Draw navmesh
```

`PathingFixes.PadlockApi`:

```csharp
bool IsPadlocked(WorldInteractiveObject target)
bool CanOpenFrom(WorldInteractiveObject target, Vector3 position)
WorldInteractiveObject[] All()                  // opened ones too
bool TryGetDoorFrame(WorldInteractiveObject target, out Vector3 center, out Vector3 padlockSide)
int ThroughLink(WorldInteractiveObject target, out Vector3 padlockEnd, out Vector3 farEnd)
bool HasLink(WorldInteractiveObject target)     // the door has a NavMeshDoorLink
bool IsDoorwayBlocked(WorldInteractiveObject target)
int NavAgentType
```

Reference the DLL, or find it by name so your mod still loads without this one:

```csharp
var api = Type.GetType("PathingFixes.PathingApi, PathingFixes");
var isNoGo = api?.GetMethod("IsNoGo");
bool bad = isNoGo != null && (bool)isNoGo.Invoke(null, new object[] { position });
```

Main thread only. More in [DEVELOPMENT.md](DEVELOPMENT.md#api-for-other-mods).

## Building

Needs the .NET 10 SDK and SPT 5.0. Start the game once first so BepInEx makes its `interop` folder.

```
dotnet build -c Release -p:SPTPath="<your SPT folder>"
```

## Issues

[GitHub issues](https://github.com/MrFums/PathingFixes-SPT5/issues), or my thread "fums mods" in mods-development on the SPT Pub Discord ([link](https://discord.com/channels/875684761291599922/1562201063535415536)).

MIT license.
