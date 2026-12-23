using System;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PathingFixes.Doors
{
    // Big gates that aren't doors to the bots: ones a switch works, and exfil gates such as Reserve's D-2. The navmesh
    // runs straight through them. Each gets boxes of its own, the shape of its solid parts, that cut the navmesh while
    // it is shut. There are only a handful on a map, so twice a second each one is simply asked whether it is open.
    internal static class Gates
    {
        private const float AskEvery = 0.5f;

        // Smaller solid parts (a lever, a button box) don't stop anybody.
        private const float GateHeight = 1f, GateWidth = 0.8f;

        private sealed class Gate
        {
            internal MonoBehaviour Owner;
            internal Func<bool> IsOpen;
            internal readonly List<GameObject> Boxes = new List<GameObject>();
            internal bool Blocked;

            internal void Set(bool blocked)
            {
                Blocked = blocked;
                foreach (GameObject box in Boxes)
                {
                    if (box != null)
                    {
                        box.SetActive(blocked);
                    }
                }
            }
        }

        private static readonly Dictionary<IntPtr, Gate> Known = new Dictionary<IntPtr, Gate>();
        private static float _askAt;

        internal static void Hook(Harmony harmony)
        {
            var started = PathingFixesPlugin.Require(AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted)), "GameWorld.OnGameStarted");
            harmony.Patch(started, postfix: new HarmonyMethod(typeof(Gates), nameof(OnRaidStarted)));
        }

        // True when the object is one of these gates; blocked says whether it is cut out of the navmesh now.
        internal static bool TryGetBlocked(MonoBehaviour gate, out bool blocked)
        {
            blocked = gate != null && Known.TryGetValue(gate.Pointer, out Gate g) && g.Blocked;
            return gate != null && Known.ContainsKey(gate.Pointer);
        }

        public static void OnRaidStarted()
        {
            Known.Clear();
            try
            {
                int switches = FindSwitchGates();
                int exfils = FindExfilGates();
                PathingFixesPlugin.Log.LogInfo($"Gates shut at raid start: {switches} on a switch, {exfils} on an exfil");
                TestCounters.Add("navmesh.switchblockers", switches);
                TestCounters.Add("navmesh.exfilblockers", exfils);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Gates failed: {ex}");
            }
        }

        internal static void Tick()
        {
            if (Known.Count == 0 || Time.time < _askAt && _askAt - Time.time <= AskEvery)
            {
                return;
            }
            _askAt = Time.time + AskEvery;

            List<IntPtr> gone = null;
            foreach (var pair in Known)
            {
                Gate gate = pair.Value;
                if (gate.Owner == null)
                {
                    (gone ??= new List<IntPtr>()).Add(pair.Key);
                    continue;
                }
                bool shut = !gate.IsOpen();
                if (shut != gate.Blocked)
                {
                    gate.Set(shut);
                    PathingApi.RaiseDoorwayBlockChanged(gate.Owner, shut);
                }
            }
            if (gone != null)
            {
                foreach (IntPtr p in gone)
                {
                    Known.Remove(p);
                }
            }
        }

        private static int FindSwitchGates()
        {
            int found = 0;
            int solid = LayersMaskController.LowPolyColliderLayer;
            foreach (Switch s in Object.FindObjectsOfType<Switch>())
            {
                if (s == null || !s.enabled || s.DoorState != EDoorState.Shut)
                {
                    continue;
                }
                var gate = new Gate { Owner = s, IsOpen = () => s.DoorState == EDoorState.Open };
                foreach (Collider part in s.GetComponentsInChildren<Collider>())
                {
                    if (part != null && part.gameObject.layer == solid && BigEnough(part))
                    {
                        gate.Boxes.Add(BoxFor(part));
                    }
                }
                found += Keep(gate);
            }
            return found;
        }

        private static int FindExfilGates()
        {
            int found = 0;
            foreach (ExfiltrationDoor d in Object.FindObjectsOfType<ExfiltrationDoor>())
            {
                // A gate made of several is one gate: the outer one stands for it.
                if (d == null || !d.enabled || d.Subscribee == null || d.CollisionColliders == null || InsideAnother(d) || ExfilOpen(d))
                {
                    continue;
                }
                var gate = new Gate { Owner = d, IsOpen = () => ExfilOpen(d) };
                foreach (Collider part in d.CollisionColliders)
                {
                    if (part != null)
                    {
                        gate.Boxes.Add(BoxFor(part));
                    }
                }
                found += Keep(gate);
            }
            return found;
        }

        private static int Keep(Gate gate)
        {
            if (gate.Boxes.Count == 0)
            {
                return 0;
            }
            gate.Set(true);
            Known[gate.Owner.Pointer] = gate;
            return 1;
        }

        private static bool InsideAnother(ExfiltrationDoor d)
        {
            Transform above = d.transform.parent;
            return above != null && above.GetComponentInParent<ExfiltrationDoor>() != null;
        }

        private static bool ExfilOpen(ExfiltrationDoor d)
        {
            var openWhen = d.OpenStatus;
            if (openWhen == null || d.Subscribee == null)
            {
                return false;
            }
            EExfiltrationStatus now = d.Subscribee.Status;
            foreach (EExfiltrationStatus status in openWhen)
            {
                if (status == now)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool BigEnough(Collider part)
        {
            Vector3 size = part.bounds.size;
            return size.y >= GateHeight && Mathf.Max(size.x, size.z) >= GateWidth;
        }

        // A box collider's box as it stands, turned the way it is turned; any other shape by its outer bounds.
        private static GameObject BoxFor(Collider part)
        {
            var go = new GameObject("PathingFixes gate");
            NavMeshObstacle cut = go.AddComponent<NavMeshObstacle>();
            cut.shape = NavMeshObstacleShape.Box;
            BoxCollider box = part.TryCast<BoxCollider>();
            if (box != null)
            {
                Transform t = part.transform;
                go.transform.SetPositionAndRotation(t.position, t.rotation);
                go.transform.localScale = t.lossyScale;
                cut.center = box.center;
                cut.size = box.size;
            }
            else
            {
                Bounds b = part.bounds;
                go.transform.position = b.center;
                cut.center = Vector3.zero;
                cut.size = b.size;
            }
            cut.carving = true;
            return go;
        }
    }
}
