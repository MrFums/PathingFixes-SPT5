using System;
using System.Collections.Generic;
using EFT.Interactive;
using PathingFixes.Rooms;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PathingFixes.Doors
{
    // The one place that keeps an eye on the map's doors. It reads a few of them each frame, so every door is seen at
    // least four times a second, and tells the rest of the mod when one has a new state. Whatever changed the door
    // (a key, a kick, a bot, another mod) makes no difference: nothing has to be hooked for it.
    internal static class DoorWatch
    {
        private const float Round = 0.25f;

        private sealed class Seen
        {
            internal Door Door;
            internal EDoorState State;
        }

        private static readonly List<Seen> Doors = new List<Seen>();
        private static int _next;
        private static float _owed;

        // Starts watching this map's doors and returns them.
        internal static List<Door> Begin()
        {
            Clear();
            var found = new List<Door>();
            foreach (Door door in Object.FindObjectsOfType<Door>())
            {
                if (door != null)
                {
                    Doors.Add(new Seen { Door = door, State = door.DoorState });
                    found.Add(door);
                }
            }
            return found;
        }

        internal static void Clear()
        {
            Doors.Clear();
            _next = 0;
            _owed = 0f;
        }

        internal static void Tick()
        {
            if (Doors.Count == 0)
            {
                return;
            }
            _owed = Math.Min(Doors.Count, _owed + Doors.Count * Time.deltaTime / Round);
            for (; _owed >= 1f; _owed -= 1f)
            {
                _next = (_next + 1) % Doors.Count;
                Seen seen = Doors[_next];
                if (seen.Door == null)
                {
                    continue;
                }
                EDoorState now = seen.Door.DoorState;
                if (now == seen.State)
                {
                    continue;
                }
                EDoorState before = seen.State;
                seen.State = now;
                try
                {
                    Tell(seen.Door, before, now);
                }
                catch (Exception ex)
                {
                    PathingFixesPlugin.Log.LogError($"Door {seen.Door.Id} {before} to {now}: {ex}");
                }
            }
        }

        private static void Tell(Door door, EDoorState before, EDoorState now)
        {
            bool locked = now == EDoorState.Locked;
            if (locked != (before == EDoorState.Locked))
            {
                if (locked)
                {
                    DoorGaps.OnLocked(door);
                }
                else
                {
                    TestCounters.Add("navmesh.doorlinks.unlocked");
                }
                Barriers.OnLock(door, locked);
            }
            RoomFloors.OnDoor(door, now);
        }
    }
}
