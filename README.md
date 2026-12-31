# Pathing Fixes

The navmesh on post 1.0 is mostly fine as BSG actually did a good job with it this time around. However, there are a few gaps which are mostly exposed by Orbits pathing; this mod aims to fix that.

Bots in SPT 5.0 can't get to a lot of the map. They won't path through some doors even after they've been unlocked, loads of locked rooms have no navmesh inside, and big parts of Shoreline, Woods and Interchange are missing it completely. This mod adds what's missing.

You probably won't notice much if this is the only bot mod you run. It opens the map up, but something like ORBIT has to actually send bots there. ORBIT for SPT 5 won't run without it.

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
- A few locked rooms still don't work, and there's one padlocked door at Customs dorms bots leave alone because they got stuck behind it

If a game update changes the navmesh on Shoreline, Woods or Interchange, that map goes back to the game's one until I update the mod.

## Install

Extract the zip into your SPT folder. If you play with Fika, everyone needs it, and so does the headless.

## Settings

They're in F12 and take effect next raid. With Fika it's the settings on the host or headless that count.

- `Navmesh fills` turns the added map areas off, for all maps or one at a time
- `Room floors` turns the added rooms off
- `Draw navmesh` shows the navmesh around you in raid. It's off by default and works straight away

MIT license. If you make mods and want to hook into this, look at `DEVELOPMENT.md`.
