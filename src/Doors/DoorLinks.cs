using System;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes.Doors
{
    // A bot only opens doors the map has a NavMeshDoorLink for, and the maps miss some, locked rooms mostly. The missing
    // ones are added right before the game collects its door links, so the game itself sets them up with the rest and
    // can't tell them apart. After that the locked doors are cut out of the navmesh (Barriers).
    internal static class DoorLinks
    {
        // Links made here carry this name, so other mods can tell them from the map's own.
        internal const string LinkName = "PathingFixes_Door_";

        // The game looks for a door within 5.2 m of the bot, in the AI cell the bot stands in (10 x 5 x 10 m).
        private const float BotLooks = 6f, BotLooksUp = 2.5f;

        private const float LeafMin = 0.7f, LeafMax = 2f, LeafUsual = 1f;

        // Where a door's leaf reaches, from its hinge.
        internal struct Reach
        {
            internal Vector3 Hinge, Shut, Open, Kicked;
        }

        internal static void Hook(Harmony harmony)
        {
            harmony.Patch(PathingFixesPlugin.Require(AccessTools.Method(typeof(BotDoorsController), nameof(BotDoorsController.RefreshData)), "BotDoorsController.RefreshData"),
                prefix: new HarmonyMethod(typeof(DoorLinks), nameof(BeforeGameCollects)));
            harmony.Patch(PathingFixesPlugin.Require(AccessTools.Method(typeof(BotsController), nameof(BotsController.Init)), "BotsController.Init"),
                postfix: new HarmonyMethod(typeof(DoorLinks), nameof(OnBotsReady)));
        }

        public static void BeforeGameCollects(BotDoorsController __instance, BotsController bc)
        {
            try
            {
                AddMissing(__instance, bc.CoversData);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Door links failed: {ex}");
            }
        }

        public static void OnBotsReady()
        {
            try
            {
                LockUp();
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Locked doors failed: {ex}");
            }
            // Other mods wait for this, so it is raised whatever happened above.
            PathingApi.RaiseDoorLinksReady();
        }

        private static void AddMissing(BotDoorsController doors, AICoversData cells)
        {
            var links = doors._navMeshDoorLinks;
            if (links == null)
            {
                links = new Il2CppSystem.Collections.Generic.List<NavMeshDoorLink>();
                foreach (NavMeshDoorLink link in UnityEngine.Object.FindObjectsOfType<NavMeshDoorLink>())
                {
                    links.Add(link);
                }
                doors._navMeshDoorLinks = links;
            }
            var have = new HashSet<string>();
            int id = 0;
            for (int i = 0; i < links.Count; i++)
            {
                NavMeshDoorLink link = links[i];
                if (link != null)
                {
                    have.Add(link.DoorId ?? "");
                    id = Math.Max(id, link.Id);
                }
            }

            int made = 0, odd = 0;
            Transform home = null;
            foreach (Door door in UnityEngine.Object.FindObjectsOfType<Door>())
            {
                if (door == null || have.Contains(door.Id ?? "") || !CanBeOpened(door))
                {
                    continue;
                }
                if (!Measure(door, out Reach reach))
                {
                    odd++;
                    continue;
                }
                home ??= new GameObject("PathingFixes doors").transform;
                NavMeshDoorLink link = Make(door, reach, home, LinkName + made++, ++id);
                links.Add(link);
                ShowToBots(cells, link, reach.Hinge);
            }
            PathingFixesPlugin.Log.LogInfo($"Door links: {links.Count - made} on the map, {made} added" + (odd > 0 ? $", {odd} doors left out (no leaf to measure)" : ""));
            TestCounters.Add("navmesh.doorlinks.added", made);
        }

        private static bool CanBeOpened(Door door) =>
            door.Operatable || door.CanBeBreached || !string.IsNullOrEmpty(door.KeyId) || Padlocks.Find(door) != null;

        private static NavMeshDoorLink Make(Door door, Reach reach, Transform home, string name, int id)
        {
            var go = new GameObject(name);
            go.transform.SetParent(home, false);
            go.transform.position = reach.Hinge;
            NavMeshDoorLink link = go.AddComponent<NavMeshDoorLink>();
            link.Id = id;
            link.DoorId = door.Id;
            link.ShallTryInteract = true;
            // The game's "Open" pair is the doorway a bot has to cross, its "Close" pairs are where the leaf ends up.
            link.Open1 = link.Close1 = reach.Hinge;
            link.Open2 = reach.Shut;
            link.Close2_Normal = reach.Open;
            link.Close2_Breach = reach.Kicked;
            link.MidOpen = Vector3.Lerp(reach.Hinge, reach.Shut, 0.5f);
            link.MidClose = Vector3.Lerp(reach.Hinge, reach.Open, 0.5f);
            link.TryCreateCrave();
            return link;
        }

        private static void ShowToBots(AICoversData cells, NavMeshDoorLink link, Vector3 door)
        {
            var span = new Vector3(BotLooks, BotLooksUp, BotLooks);
            Vector3Int a = cells.GetIndexes(door - span), b = cells.GetIndexes(door + span);
            for (int x = Math.Max(0, a.x); x <= Math.Min(cells.MaxX - 1, b.x); x++)
            {
                for (int y = Math.Max(0, a.y); y <= Math.Min(cells.MaxY - 1, b.y); y++)
                {
                    for (int z = Math.Max(0, a.z); z <= Math.Min(cells.MaxZ - 1, b.z); z++)
                    {
                        cells.GetVoxelSafeByIndexes(x, y, z)?.AddDoor(link);
                    }
                }
            }
        }

        private static void LockUp()
        {
            Barriers.Begin();
            DoorGaps.Clear();
            var linkOf = new Dictionary<IntPtr, NavMeshDoorLink>();
            var links = BotDoorsController.CreateOrFind(false)?._navMeshDoorLinks;
            for (int i = 0; links != null && i < links.Count; i++)
            {
                if (links[i] != null && links[i].Door != null)
                {
                    linkOf[links[i].Door.Pointer] = links[i];
                }
            }

            int total = 0, locked = 0, padlocked = 0;
            foreach (Door door in DoorWatch.Begin())
            {
                if (!linkOf.TryGetValue(door.Pointer, out NavMeshDoorLink link))
                {
                    continue;
                }
                total++;
                Padlocks.Entry padlock = Padlocks.Find(door);
                bool shutOut = door.DoorState == EDoorState.Locked && padlock == null;
                Barriers.Take(door, link, shutOut);
                if (padlock != null)
                {
                    padlock.Link = link;
                    padlocked++;
                    continue;   // Padlocks makes its own link through the doorway
                }
                locked += shutOut ? 1 : 0;
                if (Measure(door, out Reach reach))
                {
                    Vector3 along = (reach.Shut - reach.Hinge).normalized;
                    Vector3 sill = Vector3.Lerp(reach.Hinge, reach.Shut, 0.5f);
                    sill.y = Leaf(door).bounds.min.y;
                    DoorGaps.Watch(door, link, sill, Vector3.Cross(Vector3.up, along).normalized);
                }
            }
            PathingFixesPlugin.Log.LogInfo($"Doorways: {total}, {locked} locked, {padlocked} padlocked");
            TestCounters.Add("navmesh.doorlinks.locked", locked);
        }

        // Measured from the leaf as it hangs now: it reaches from the hinge through its own middle and as far again. The
        // other positions are that same line, swung round the hinge by the angle between the two states.
        internal static bool Measure(Door door, out Reach reach)
        {
            reach = default;
            Collider leaf = Leaf(door);
            if (leaf == null)
            {
                return false;
            }
            Vector3 hinge = door.transform.position;
            Vector3 arm = (leaf.bounds.center - hinge) * 2f;
            arm.y = 0f;
            float width = arm.magnitude;
            if (width < 0.2f)
            {
                return false;    // hung from its middle, or lying flat
            }
            if (width < LeafMin || width > LeafMax)
            {
                arm *= LeafUsual / width;
            }
            Vector3 To(EDoorState state) => hinge + Swing(door, state) * arm;
            reach.Hinge = hinge;
            reach.Shut = To(EDoorState.Shut);
            reach.Open = To(EDoorState.Open);
            reach.Kicked = To(EDoorState.Breaching);
            return true;
        }

        // The turn that takes the leaf from where it hangs now to where it is in another state.
        internal static Quaternion Swing(Door door, EDoorState state) =>
            door.GetDoorRotation(door.GetAngle(state)) * Quaternion.Inverse(door.GetDoorRotation(door.CurrentAngle));

        // The leaf: the door's biggest solid part.
        internal static Collider Leaf(Door door)
        {
            Collider leaf = null;
            float biggest = 0f;
            var parts = door.CollisionColliders;
            for (int i = 0; parts != null && i < parts.Count; i++)
            {
                Collider part = parts[i];
                if (part == null || part.isTrigger)
                {
                    continue;
                }
                Vector3 size = part.bounds.size;
                float volume = size.x * size.y * size.z;
                if (volume > biggest)
                {
                    biggest = volume;
                    leaf = part;
                }
            }
            return leaf;
        }
    }
}
