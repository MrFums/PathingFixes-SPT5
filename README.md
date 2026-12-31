# Pathing Fixes

The navmesh on post 1.0 is mostly fine as BSG actually did a good job with it this time around. However, there are a few gaps which are mostly exposed by mods that send bots further into the map; this mod aims to fix that.

## What's wrong with it

The navmesh is what bots walk on. No navmesh, no bots.

In SPT 5.0 they won't path through some doors even after they've been unlocked, loads of locked rooms have no navmesh inside, and big parts of Shoreline, Woods and Interchange are missing it completely. This mod adds what's missing.

You probably won't notice much if this is the only bot mod you run. It opens the map up, but you need a mod that sends bots further into the map for them to actually go there.

## What it does

- Fills in the big areas with no navmesh on Shoreline, Woods and Interchange
- Gives Blackout Labs the normal Labs navmesh, because it doesn't have one at all. If another mod already adds one, it's left alone
- Adds navmesh to just over 100 rooms that didn't have any, mostly locked ones. It only goes in once the door is unlocked
- Lets bots path through doors they couldn't before. Locked doors block them until they're unlocked
- Stops bots trying to walk through big gates that are still shut, like the roller gates on Labs
- Bots can open the new padlocked doors, but only from the side the padlock is on. They don't really aim at it, the padlock comes off and you hear a shot

## What it doesn't do

- It doesn't tell bots where to go, and it doesn't touch spawns, loot or how they fight
- It doesn't fix every spot. Maps I haven't named keep the game's navmesh, they only get the room and door fixes
- A few rooms still don't work, and there's one padlocked door at Customs dorms bots leave alone because they got stuck behind it

If a game update changes the navmesh on Shoreline, Woods or Interchange, that map goes back to the game's one until I update the mod.

## Install

Extract the zip into your SPT folder. There's no server part.

If you play with Fika, everyone needs it, and so does the headless.

To update, extract it over the old one.

## Settings

They're in F12 and take effect next raid. With Fika it's the settings on the host or headless that count.

- `Navmesh fills` turns the added map areas off, for all maps or one at a time
- `Room floors` turns the added rooms off
- `Draw navmesh` shows the navmesh around you in raid. It's off by default and works straight away

## API

This is for people making mods, skip it if you're just playing.

Your mod can use the navmesh stuff in here. Nothing in it changes the game until you call it.

**Minefields and sniper zones**

- `IsNoGo(position)` says if a spot is in a minefield or sniper zone that's switched on, so you don't send bots there to die
- `NoGoZones()` gives you every minefield and sniper zone on the map, switched off ones too (check `zone.enabled`)

It's only those two. Fires and barbed wire aren't in it.

**Paths**

- `TryCalculatePath` gets a path between two points and tells you if it goes all the way
- `TryCalculatePathInto` does the same but fills your own list
- `SampleOnMesh` finds the nearest navmesh to a point
- `PathLength` gives you the length of a path

**Doors and gates**

- `IsDoorwayBlocked` says if bots are kept out of a doorway or gate right now
- `GetDoorLink` gets a door's navmesh link
- `IsAddedDoorLink` says if this mod added that link. Their names all start with `AddedDoorLinkPrefix`
- `DoorLinksBuilt` is true once the door links are in for the raid

**Changing the navmesh**

- `AddLink` joins two bits of navmesh, like over a gap or through a hole in a fence. It retries if it doesn't join and goes away when the raid ends
- `LinkState` tells you if your link worked, `RemoveLink` takes it out
- `BlockArea` cuts a box out of the navmesh so bots walk around it, for as long as you want
- `UnblockArea` puts it back, `IsAreaBlocked` says if it's still there
- `NavAgentType` is what you need if you add your own links with `NavMesh.AddLink`
- `SetNavAgentType` is for mods that swap in their own navmesh

**Events**

- `DoorLinksReady` when the door links are in at the start of a raid
- `PadlockOpened` when a padlock comes off, with the bot that did it (null if it was a player)
- `DoorwayBlockChanged` when a doorway or gate gets blocked or opened up
- `DebugLines` lets you draw your own lines in `Draw navmesh`

**Padlocks**

These are in `PathingFixes.PadlockApi`, everything above is in `PathingFixes.PathingApi`.

- `IsPadlocked` says if a door or crate has a padlock on it
- `CanOpenFrom` says if a bot can open it from where it's standing
- `All` gives you everything with a padlock this raid, opened or not
- `TryGetDoorFrame` gives you the middle of the door and which side the padlock is on
- `HasLink` says if a padlocked door has a link through it, `ThroughLink` gives you both ends of it
- `IsDoorwayBlocked` and `NavAgentType` are in here too, same as above

You can reference the DLL, or find it by name so your mod still runs without this one:

```csharp
var api = Type.GetType("PathingFixes.PathingApi, PathingFixes");
var isNoGo = api?.GetMethod("IsNoGo");
bool bad = isNoGo != null && (bool)isNoGo.Invoke(null, new object[] { position });
```

Call everything from the main thread. Check `ApiVersion` first, it's 2 right now. The rest is in [DEVELOPMENT.md](DEVELOPMENT.md#api-for-other-mods).

## Issues

Post on [GitHub issues](https://github.com/MrFums/PathingFixes-SPT5/issues), or in my thread "fums mods" in mods-development on the SPT Pub Discord ([link](https://discord.com/channels/875684761291599922/1562201063535415536)).

MIT license.
