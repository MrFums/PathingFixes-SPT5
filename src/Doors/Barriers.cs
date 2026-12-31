using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PathingFixes.Doors
{
    // Things that stand in a bot's way until somebody opens them, cut out of the navmesh for as long as they do:
    //  - locked doors, with a cut in the shape of the leaf;
    //  - gates that aren't doors to the bots (a switch works them, or an exfil such as Reserve's D-2). These are found by
    //    what they are in the world, not by a list: solid, person-sized, and floor under them that bots would walk on.
    //    A gate counts as open once its parts have moved away from where they stood, or it says it is open.
    internal static class Barriers
    {
        private const float GatesAfter = 2f;      // after the bots are ready, and never before the raid runs: gates are put in place by then
        private const float AskEvery = 0.5f;
        private const float MovedAway = 0.5f;
        private const float GateHeight = 1.8f;    // car doors are lower than this

        private sealed class Gate
        {
            internal readonly List<MonoBehaviour> Owners = new List<MonoBehaviour>();
            internal Func<bool> SaysOpen;
            internal readonly List<Part> Parts = new List<Part>();
            internal bool Up;

            internal bool InTheWay()
            {
                if (SaysOpen())
                {
                    return false;
                }
                foreach (Part p in Parts)
                {
                    if (p.Solid != null && (p.Solid.transform.TransformPoint(p.Spot) - p.Stood).sqrMagnitude < MovedAway * MovedAway)
                    {
                        return true;
                    }
                }
                return false;
            }

            internal void Set(bool up)
            {
                Up = up;
                foreach (Part p in Parts)
                {
                    if (p.Cut != null)
                    {
                        p.Cut.carving = up;
                    }
                }
            }
        }

        private sealed class Part
        {
            internal Collider Solid;
            internal Vector3 Spot, Stood;     // its middle, seen from the part itself and in the world
            internal NavMeshObstacle Cut;
        }

        private static readonly Dictionary<IntPtr, NavMeshObstacle> DoorCuts = new Dictionary<IntPtr, NavMeshObstacle>();
        private static readonly Dictionary<IntPtr, Gate> GateOf = new Dictionary<IntPtr, Gate>();
        private static readonly List<Gate> Gates = new List<Gate>();
        private static Transform _home;
        private static float _gatesAt, _askAt;

        internal static void Clear()
        {
            DoorCuts.Clear();
            GateOf.Clear();
            Gates.Clear();
            _home = null;
            _gatesAt = 0f;
        }

        // Raid start: the doors now, the gates a moment later.
        internal static void Begin()
        {
            Clear();
            _home = new GameObject("PathingFixes barriers").transform;
            _gatesAt = Time.time + GatesAfter;
        }

        // Takes over a door's cut. It is handed to the door's link as its "closed" obstacle, since ORBIT switches that one
        // off to send a squad through a door it is about to unlock.
        internal static void Take(Door door, NavMeshDoorLink link, bool up)
        {
            // An obstacle that sits on the door itself would keep the doorway shut for good. The game quiets it in the
            // same way, but only on doors that start the raid unlocked.
            foreach (NavMeshObstacle own in door.GetComponentsInChildren<NavMeshObstacle>())
            {
                if (own != null)
                {
                    own.carving = false;
                }
            }
            NavMeshObstacle cut = link.Carver_Closed;
            Collider leaf = DoorLinks.Leaf(door);
            if (leaf != null)
            {
                if (cut != null)
                {
                    cut.carving = false;
                    cut.enabled = false;
                }
                link.Carver_Closed = cut = Solid.Cut(leaf, "PathingFixes locked door", _home);
                // It belongs in the doorway, also when the door stands open now.
                Quaternion shut = DoorLinks.Swing(door, EDoorState.Shut);
                Transform at = cut.transform;
                Vector3 hinge = door.transform.position;
                at.SetPositionAndRotation(hinge + shut * (at.position - hinge), shut * at.rotation);
            }
            if (cut == null)
            {
                return;
            }
            cut.enabled = true;     // no leaf to measure: the one the link came with has to do
            cut.carving = up;
            DoorCuts[door.Pointer] = cut;
        }

        internal static void OnLock(Door door, bool locked)
        {
            // A padlocked door is left open to bots, who may come through from the padlock's side (Padlocks).
            Set(door, locked && Padlocks.Find(door) == null);
        }

        // Cuts a door out of the navmesh, or lets bots through again.
        internal static void Set(Door door, bool up)
        {
            if (door == null || !DoorCuts.TryGetValue(door.Pointer, out NavMeshObstacle cut) || cut == null || cut.carving == up)
            {
                return;
            }
            cut.carving = up;
            PathingApi.RaiseDoorwayBlockChanged(door, up);
        }

        internal static bool IsUp(MonoBehaviour thing)
        {
            if (thing == null)
            {
                return false;
            }
            if (DoorCuts.TryGetValue(thing.Pointer, out NavMeshObstacle cut))
            {
                return cut != null && cut.enabled && cut.carving;
            }
            return GateOf.TryGetValue(thing.Pointer, out Gate gate) && gate.Up;
        }

        internal static void Tick()
        {
            if (_gatesAt > 0f && Time.time >= _gatesAt && Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance.Status == GameStatus.Started)
            {
                _gatesAt = 0f;
                FindGates();
            }
            if (Gates.Count == 0 || Time.time < _askAt && _askAt - Time.time <= AskEvery)
            {
                return;
            }
            _askAt = Time.time + AskEvery;
            for (int i = Gates.Count - 1; i >= 0; i--)
            {
                Gate gate = Gates[i];
                if (gate.Owners[0] == null)
                {
                    Gates.RemoveAt(i);
                    continue;
                }
                bool up = gate.InTheWay();
                if (up != gate.Up)
                {
                    gate.Set(up);
                    foreach (MonoBehaviour owner in gate.Owners)
                    {
                        if (owner != null)
                        {
                            PathingApi.RaiseDoorwayBlockChanged(owner, up);
                        }
                    }
                }
            }
        }

        private static void FindGates()
        {
            var taken = new Dictionary<IntPtr, Gate>();
            int worked = 0, exfils = 0;
            foreach (WorldInteractiveObject thing in Object.FindObjectsOfType<WorldInteractiveObject>())
            {
                if (thing == null || thing.TryCast<Door>() != null || thing.TryCast<LootableContainer>() != null)
                {
                    continue;
                }
                worked += Consider(thing, new List<Collider>(thing.GetComponentsInChildren<Collider>()), () => thing.DoorState == EDoorState.Open, taken);
            }
            foreach (ExfiltrationDoor door in Object.FindObjectsOfType<ExfiltrationDoor>())
            {
                if (door == null || !door.enabled || door.Subscribee == null)
                {
                    continue;
                }
                // Its moving parts can hang elsewhere in the scene, so they come from the gate's own list.
                var parts = new List<Collider>();
                for (int i = 0; door.CollisionColliders != null && i < door.CollisionColliders.Count; i++)
                {
                    parts.Add(door.CollisionColliders[i]);
                }
                exfils += Consider(door, parts, () => LetsOut(door), taken);
            }
            PathingFixesPlugin.Log.LogInfo($"Gates shut at raid start: {worked} on a switch, {exfils} on an exfil");
            TestCounters.Add("navmesh.switchblockers", worked);
            TestCounters.Add("navmesh.exfilblockers", exfils);
        }

        private static int Consider(MonoBehaviour owner, List<Collider> parts, Func<bool> saysOpen, Dictionary<IntPtr, Gate> taken)
        {
            if (saysOpen())
            {
                return 0;
            }
            var gate = new Gate { SaysOpen = saysOpen };
            gate.Owners.Add(owner);
            foreach (Collider part in parts)
            {
                if (!Solid.Stops(part) || part.bounds.size.y < GateHeight)
                {
                    continue;
                }
                if (taken.TryGetValue(part.Pointer, out Gate other))
                {
                    // Two scripts on one gate: it is the same barrier for both.
                    if (!GateOf.ContainsKey(owner.Pointer))
                    {
                        other.Owners.Add(owner);
                        GateOf[owner.Pointer] = other;
                    }
                    continue;
                }
                if (!Solid.HasFloorUnder(part))
                {
                    if (TestCounters.On)
                    {
                        PathingFixesPlugin.Log.LogInfo($"Gate {owner.name}: no floor under {part.name} at {part.bounds.center}, no cut");
                    }
                    continue;
                }
                Vector3 stood = part.bounds.center;
                gate.Parts.Add(new Part
                {
                    Solid = part,
                    Stood = stood,
                    Spot = part.transform.InverseTransformPoint(stood),
                    Cut = Solid.Cut(part, "PathingFixes gate", _home),
                });
                taken[part.Pointer] = gate;
            }
            if (gate.Parts.Count == 0)
            {
                return 0;
            }
            PathingFixesPlugin.Log.LogInfo($"Gate {owner.name} at {gate.Parts[0].Stood}: shut, cut out of the navmesh");
            gate.Set(true);
            Gates.Add(gate);
            GateOf[owner.Pointer] = gate;
            return 1;
        }

        private static bool LetsOut(ExfiltrationDoor door)
        {
            var open = door.OpenStatus;
            if (open == null || door.Subscribee == null)
            {
                return false;
            }
            for (int i = 0; i < open.Length; i++)
            {
                if (open[i] == door.Subscribee.Status)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
