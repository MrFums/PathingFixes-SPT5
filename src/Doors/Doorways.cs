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
    // One Doorway per door for the length of a raid. A doorway owns two things: the link bots use to see the door
    // (the map's own when there is one, otherwise one made here), and whether the doorway is cut out of the navmesh.
    // The rule for the cut is a single line, Doorway.ShouldBlock, applied at raid start and again every time the door
    // reports a new state, so nothing has to remember what the door was before.
    internal static class Doorways
    {
        // Links made here carry this name, so other mods can tell them from the map's own.
        internal const string LinkName = "PathingFixes_Door_";

        // A bot looks for doors in the AI cell it stands in. A link is listed in every cell within this many metres
        // of its door, so a bot sees the door before it reaches it, whichever cell it comes from.
        private const float SeenFrom = 8f, SeenFromHeight = 3f, SeenStep = 4f;

        private const float LeafMin = 0.7f, LeafMax = 2f, LeafDefault = 1f;

        private sealed class Doorway
        {
            internal Door Door;
            internal NavMeshDoorLink Link;
            internal Padlocks.Entry Padlock;

            // Locked means no way through, unless it is a padlock: bots may open those from one side (Padlocks).
            private bool ShouldBlock(EDoorState state) => state == EDoorState.Locked && Padlock == null;

            // Returns true when the doorway changed.
            internal bool Apply(EDoorState state)
            {
                NavMeshObstacle cut = Link != null ? Link.Carver_Closed : null;
                if (cut == null)
                {
                    return false;
                }
                bool block = ShouldBlock(state);
                bool changed = cut.carving != block;
                cut.enabled = true;
                cut.carving = block;
                return changed;
            }

            internal void OnState(EDoorState before, EDoorState now)
            {
                try
                {
                    // Only a change of the lock matters; opening and shutting leave the doorway as it is.
                    if ((before == EDoorState.Locked) == (now == EDoorState.Locked))
                    {
                        return;
                    }
                    if (now != EDoorState.Locked)
                    {
                        TestCounters.Add("navmesh.doorlinks.unlocked");
                    }
                    if (Apply(now))
                    {
                        PathingApi.RaiseDoorwayBlockChanged(Door, now == EDoorState.Locked);
                    }
                }
                catch (Exception ex)
                {
                    PathingFixesPlugin.Log.LogError($"Doorway state change: {ex}");
                }
            }
        }

        internal static void Hook(Harmony harmony)
        {
            var init = PathingFixesPlugin.Require(AccessTools.Method(typeof(BotsController), nameof(BotsController.Init)), "BotsController.Init");
            harmony.Patch(init, postfix: new HarmonyMethod(typeof(Doorways), nameof(OnBotsReady)));
        }

        public static void OnBotsReady(BotsController __instance)
        {
            try
            {
                SetUp(__instance);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Doorways failed: {ex}");
            }
            // Other mods wait for this, so it is raised whatever happened above.
            PathingApi.RaiseDoorLinksReady();
        }

        private static void SetUp(BotsController bots)
        {
            AICoversData cells = bots.CoversData;
            BotDoorsController registry = BotDoorsController.CreateOrFind(false);
            if (cells == null || registry == null)
            {
                PathingFixesPlugin.Log.LogWarning("Doorways skipped: the map has no AI cells or doors controller");
                return;
            }

            var mapLinks = new Dictionary<IntPtr, NavMeshDoorLink>();
            foreach (NavMeshDoorLink link in registry._navMeshDoorLinks)
            {
                if (link != null && link.Door != null)
                {
                    mapLinks[link.Door.Pointer] = link;
                }
            }

            Transform home = null;
            int made = 0, blocked = 0, padlocked = 0, total = 0;
            foreach (Door door in Object.FindObjectsOfType<Door>())
            {
                if (door == null)
                {
                    continue;
                }
                var way = new Doorway { Door = door, Padlock = Padlocks.Find(door) };
                if (mapLinks.TryGetValue(door.Pointer, out way.Link))
                {
                    WakeMapLink(way.Link, door);
                }
                else if (BotsCouldUse(door, way.Padlock))
                {
                    home ??= new GameObject("PathingFixes doors").transform;
                    way.Link = MakeLink(bots, door, home, made++);
                    registry._navMeshDoorLinks.Add(way.Link);
                    ListInCells(cells, way.Link, door.transform.position);
                }
                else
                {
                    continue;
                }

                // The doorway's own cut decides from here on: a fixed obstacle on the door would hold it shut for good.
                foreach (NavMeshObstacle fixedCut in door.GetComponentsInChildren<NavMeshObstacle>())
                {
                    if (fixedCut != null && !IsCarverOf(way.Link, fixedCut))
                    {
                        fixedCut.enabled = false;
                    }
                }

                EDoorState state = door.DoorState;
                way.Apply(state);
                door.OnDoorStateChanged += (Action<WorldInteractiveObject, EDoorState, EDoorState>)((_, before, now) => way.OnState(before, now));

                total++;
                if (way.Padlock != null)
                {
                    way.Padlock.Link = way.Link;
                    padlocked++;
                }
                else if (state == EDoorState.Locked)
                {
                    blocked++;
                }
            }

            PathingFixesPlugin.Log.LogInfo($"Doorways: {total} ({made} had no link), {blocked} locked, {padlocked} padlocked");
            TestCounters.Add("navmesh.doorlinks.added", made);
            TestCounters.Add("navmesh.doorlinks.locked", blocked);
        }

        // A door without a link is worth one if somebody can get it open: it has a padlock, a key or can be breached,
        // or it isn't locked at all and works.
        private static bool BotsCouldUse(Door door, Padlocks.Entry padlock)
        {
            if (padlock != null)
            {
                return true;
            }
            return door.DoorState == EDoorState.Locked
                ? door.CanBeBreached || !string.IsNullOrEmpty(door.KeyId)
                : door.Operatable;
        }

        // Some of the map's links are switched off and have no carvers. Switching one on makes them.
        private static void WakeMapLink(NavMeshDoorLink link, Door door)
        {
            if (link.ShallTryInteract)
            {
                return;
            }
            link.ShallTryInteract = true;
            link.SetDoor(door, true);
            link.CheckAfterCreatedCarver();
        }

        private static bool IsCarverOf(NavMeshDoorLink link, NavMeshObstacle o)
        {
            IntPtr p = o.Pointer;
            return Same(link.Carver_Closed, p) || Same(link.Carver_Opened, p) || Same(link.Carver_Breached, p);
        }

        private static bool Same(NavMeshObstacle o, IntPtr p) => o != null && o.Pointer == p;

        private static NavMeshDoorLink MakeLink(BotsController bots, Door door, Transform home, int number)
        {
            var go = new GameObject(LinkName + number);
            go.transform.SetParent(home, false);
            go.transform.position = door.transform.position;
            NavMeshDoorLink link = go.AddComponent<NavMeshDoorLink>();
            link.ShallTryInteract = true;
            SetSpans(link, door);
            link.TryCreateCrave();
            link.Init(bots);
            link.SetDoor(door, true);
            return link;
        }

        // The game's names are the wrong way round to read: a link's "Open" span is the doorway itself (the leaf when
        // shut, what a bot has to have opened), its "Close" spans are where the leaf stands once opened or kicked in.
        private static void SetSpans(NavMeshDoorLink link, Door door)
        {
            Vector3 hinge = door.transform.position;
            Vector3 across = WorldInteractiveObject.GetRotationAxis(door.DoorForward, door.transform);
            float width = LeafWidth(door, hinge, LeafDirection(door, across, door.DoorState == EDoorState.Open ? EDoorState.Open : EDoorState.Shut));

            Vector3 shut = hinge + LeafDirection(door, across, EDoorState.Shut) * width;
            Vector3 open = hinge + LeafDirection(door, across, EDoorState.Open) * width;
            Vector3 kicked = hinge + LeafDirection(door, across, EDoorState.Breaching) * width;

            link.Open1 = hinge;
            link.Open2 = shut;
            link.MidOpen = (hinge + shut) * 0.5f;
            link.Close1 = hinge;
            link.Close2_Normal = open;
            link.Close2_Breach = kicked;
            link.MidClose = (hinge + open) * 0.5f;
        }

        private static Vector3 LeafDirection(Door door, Vector3 across, EDoorState state) =>
            door.GetDoorRotation(door.GetAngle(state)) * across;

        // The leaf's real width, from its biggest solid collider: its centre is half a leaf from the hinge.
        private static float LeafWidth(Door door, Vector3 hinge, Vector3 along)
        {
            Collider leaf = null;
            float biggest = 0f;
            var panels = door.CollisionColliders;
            for (int i = 0; panels != null && i < panels.Count; i++)
            {
                Collider c = panels[i];
                if (c == null || c.isTrigger)
                {
                    continue;
                }
                Vector3 size = c.bounds.size;
                float volume = size.x * size.y * size.z;
                if (volume > biggest)
                {
                    biggest = volume;
                    leaf = c;
                }
            }
            if (leaf == null)
            {
                return LeafDefault;
            }
            float width = 2f * Vector3.Dot(leaf.bounds.center - hinge, along);
            return width >= LeafMin && width <= LeafMax ? width : LeafDefault;
        }

        private static void ListInCells(AICoversData cells, NavMeshDoorLink link, Vector3 door)
        {
            var listed = new HashSet<IntPtr>();
            for (float x = -SeenFrom; x <= SeenFrom; x += SeenStep)
            {
                for (float z = -SeenFrom; z <= SeenFrom; z += SeenStep)
                {
                    for (float y = -SeenFromHeight; y <= SeenFromHeight; y += SeenFromHeight)
                    {
                        NavGraphVoxelSimple cell = cells.GetVoxelSafe(new Vector3(door.x + x, door.y + y, door.z + z), false);
                        if (cell != null && listed.Add(cell.Pointer))
                        {
                            cell.AddDoor(link);
                        }
                    }
                }
            }
        }
    }
}
