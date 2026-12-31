using System;
using System.Collections.Generic;
using EFT.Interactive;
using PathingFixes.Rooms;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes.Doors
{
    // Doorways the game's navmesh was baked shut in: floor on both sides, none under the door, so an open door still
    // leads nowhere. Such a doorway gets a link, but only while the door isn't locked or cut out of the navmesh, and
    // only when both floors lie straight in front of the door with nothing solid but the door between them.
    // Only doors a bot has been seen to walk through both ways get one (Proven). These checks alone are not enough: on
    // Streets (2026-12-30) they passed door_CIty_SE_02_Nikitskaya_2_00000, and a bot walked on the spot at it for 2.5
    // minutes. One doorway is looked at per frame.
    internal static class DoorGaps
    {
        // How far from the door the floor is looked for, best first.
        private static readonly float[] Out = { 1.2f, 0.9f, 0.6f, 1.5f };
        private const float Snap = 0.5f, Aside = 0.5f, Step = 0.5f;
        // After a lock changes the navmesh needs a moment to close or open the cut.
        private const float Settle = 1f, StartDelay = 3f, LockedLeafRetry = 10f;

        // Walked in and out by a bot on the test headless, 2026-12-30. Add a door only after the same test.
        private static readonly HashSet<string> Proven = new HashSet<string>
        {
            "door_Lighthouse_SwampVillage_00045",
            "door_Lighthouse_SummerHotel_00003",
        };

        private sealed class Gap
        {
            internal Door Door;
            internal NavMeshDoorLink Link;
            internal Vector3 Middle, Normal;
            internal float LookAt;
            internal bool Done;       // never needs a link (or can't have one)
            internal int Handle;
        }

        private static readonly List<Gap> Gaps = new List<Gap>();
        private static readonly NavMeshPath Path = new NavMeshPath();
        private static int _next, _added, _waiting;

        internal static void Watch(Door door, NavMeshDoorLink link, Vector3 middle, Vector3 normal)
        {
            if (!Proven.Contains(door.Id))
            {
                return;
            }
            Gaps.Add(new Gap { Door = door, Link = link, Middle = middle, Normal = normal, LookAt = Time.time + StartDelay });
            _waiting = Gaps.Count;
        }

        internal static void Clear()
        {
            Gaps.Clear();
            _next = _added = _waiting = 0;
        }

        internal static void Tick()
        {
            if (Gaps.Count == 0)
            {
                return;
            }
            _next = (_next + 1) % Gaps.Count;
            Gap gap = Gaps[_next];
            if (gap.Done || gap.Door == null)
            {
                return;
            }
            if (Shut(gap))
            {
                if (gap.Handle != 0)
                {
                    ManagedLinks.Remove(gap.Handle);
                    gap.Handle = 0;
                }
                gap.LookAt = Mathf.Max(gap.LookAt, Time.time + Settle);
                return;
            }
            if (gap.Handle == 0 && Time.time >= gap.LookAt)
            {
                Look(gap);
            }
        }

        // Called on every lock change, so a link never outlives the unlock by the time a whole round takes.
        internal static void OnLocked(Door door)
        {
            foreach (Gap gap in Gaps)
            {
                if (gap.Handle != 0 && gap.Door != null && gap.Door.Pointer == door.Pointer)
                {
                    ManagedLinks.Remove(gap.Handle);
                    gap.Handle = 0;
                    return;
                }
            }
        }

        private static bool Shut(Gap gap)
        {
            if (gap.Door.DoorState == EDoorState.Locked || (gap.Door.DoorState == EDoorState.Shut && !gap.Door.Operatable))
            {
                return true;
            }
            NavMeshObstacle cut = gap.Link != null ? gap.Link.Carver_Closed : null;
            return cut != null && cut.enabled && cut.carving;
        }

        private static void Look(Gap gap)
        {
            if (RoomFloors.Has(gap.Door) || !Side(gap, 1f, out Vector3 a) || !Side(gap, -1f, out Vector3 b) || Joined(a, b))
            {
                gap.Done = true;
                return;
            }
            string wall = InTheWay(a, b, out bool lockedLeaf);
            if (lockedLeaf)
            {
                gap.LookAt = Time.time + LockedLeafRetry;
                return;
            }
            if (wall != null)
            {
                gap.Done = true;
                PathingFixesPlugin.Log.LogInfo($"Doorway {gap.Door.Id}: no floor under the door, no link ({wall} in the way)");
                return;
            }
            gap.Handle = ManagedLinks.Add(a, b, true, 0.6f, "doorway " + gap.Door.Id);
            if (gap.Handle == 0)
            {
                gap.Done = true;
                return;
            }
            _added++;
            TestCounters.Add("navmesh.doorgaps.added");
            PathingFixesPlugin.Log.LogInfo($"Doorway {gap.Door.Id}: no floor under the door, link added ({_added} of {_waiting} doorways so far)");
        }

        // Floor straight out from the door on one side. A hit on the other side of the wall or round a corner is no good.
        private static bool Side(Gap gap, float sign, out Vector3 at)
        {
            at = default;
            Vector3 way = gap.Normal * sign;
            foreach (float d in Out)
            {
                if (!NavMesh.SamplePosition(gap.Middle + way * d, out NavMeshHit hit, Snap, NavMesh.AllAreas))
                {
                    continue;
                }
                Vector3 off = hit.position - gap.Middle;
                float along = Vector3.Dot(off, way);
                Vector3 side = off - way * along;
                if (Mathf.Abs(off.y) <= Step && along >= 0.35f && new Vector2(side.x, side.z).magnitude <= Aside)
                {
                    at = hit.position;
                    return true;
                }
            }
            return false;
        }

        private static bool Joined(Vector3 a, Vector3 b)
        {
            Path.ClearCorners();
            if (!NavMesh.CalculatePath(a, b, NavMesh.AllAreas, Path) || Path.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }
            var c = Path.corners;
            float length = 0f;
            for (int i = 1; i < c.Length; i++)
            {
                length += Vector3.Distance(c[i - 1], c[i]);
            }
            return length <= Vector3.Distance(a, b) + 2f;
        }

        private static string InTheWay(Vector3 a, Vector3 b, out bool lockedLeaf)
        {
            lockedLeaf = false;
            foreach (float h in new[] { 0.5f, 1.3f })
            {
                Vector3 from = a + Vector3.up * h, to = b + Vector3.up * h;
                foreach (RaycastHit hit in Physics.RaycastAll(from, to - from, Vector3.Distance(from, to), -1, QueryTriggerInteraction.Ignore))
                {
                    Collider c = hit.collider;
                    if (c == null || RoomFloors.WalkedThrough(c))
                    {
                        continue;
                    }
                    Door door = RoomFloors.DoorOf(c, hit.point);
                    if (door == null)
                    {
                        return c.name;
                    }
                    if (door.DoorState == EDoorState.Locked)
                    {
                        lockedLeaf = true;
                        return door.Id;
                    }
                }
            }
            return null;
        }
    }
}
