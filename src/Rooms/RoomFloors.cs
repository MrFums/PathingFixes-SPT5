using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PathingFixes.Rooms
{
    // Room floors: the game's navmesh has no floor in many rooms behind doors (most locked rooms, marked rooms
    // included), so bots can open the door but never walk in to loot. For each such room an offline rebake of the
    // map's own colliders gives a small navmesh holding only that room's floor (rooms/<map>-room-<n>.bundle, listed in
    // rooms/<map>-rooms.json with its doorway). It is added only once the room's door is unlocked, together with a
    // short link through the doorway, and kept only if a bot could really walk from the corridor to the room's middle
    // through it (checked with the navmesh and with rays at knee and chest height). A room that fails is taken out
    // again and logged; the game's own navmesh is never changed.
    internal static class RoomFloors
    {
        private const float DoorSearch = 2.0f;     // m from the doorway to the door's hinge
        // The link's ends come from the room list (offline, from the exact meshes: "in" on the room's floor about 1.2 m
        // from the doorway, "out" on the game's floor about 1.2 m the other way). The second try moves both ends a
        // little further from the doorway, for an end that lies where the open door leaf carves the floor.
        private static readonly float[] LinkPush = { 0f, 0.5f };
        private const float RecheckSeconds = 1.5f;  // carving after a door moves settles over a few frames
        private const float TickSeconds = 0.5f;

        private sealed class Room
        {
            internal string Id;
            internal Vector3 Center, Gate, Dir, In, Out;
            internal NavMeshData Data;
            internal Door Door;
            internal NavMeshDataInstance Mesh;
            internal NavMeshLinkInstance Link;
            internal bool Live, Failed;
            internal int Reach;
            internal float CheckAt;
            internal Vector3 Outside, Inside;
        }

        private static ConfigEntry<bool> _enabled;
        private static readonly List<Room> Rooms = new List<Room>();
        private static readonly Dictionary<string, NavMeshData> Cache = new Dictionary<string, NavMeshData>();
        private static GameWorld _world;
        private static float _next;

        internal static void Bind(ConfigFile config)
        {
            _enabled = config.Bind("Rooms", "Room floors", true,
                "Give bots floor in rooms the game's navmesh leaves out (most locked rooms), once the room's door is unlocked. Takes effect next raid.");
        }

        internal static void Hook(Harmony harmony)
        {
            var init = PathingFixesPlugin.Require(AccessTools.Method(typeof(BotsController), nameof(BotsController.Init)), "BotsController.Init");
            harmony.Patch(init, postfix: new HarmonyMethod(typeof(RoomFloors), nameof(AfterBotsInit)) { priority = Priority.Low });
            var changed = PathingFixesPlugin.Require(AccessTools.Method(typeof(NavMeshDoorLink), nameof(NavMeshDoorLink.OnDoorStateChanged)), "NavMeshDoorLink.OnDoorStateChanged");
            harmony.Patch(changed, postfix: new HarmonyMethod(typeof(RoomFloors), nameof(AfterDoorStateChange)));
        }

        public static void AfterBotsInit()
        {
            try
            {
                Clear();
                if (_enabled != null && !_enabled.Value)
                {
                    return;
                }
                Load();
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError("Room floors failed to load, none added: " + ex);
                Clear();
            }
        }

        // The door's link reports every state change; a room behind it goes live the moment it is unlocked, so a bot
        // that just opened it can walk straight in.
        public static void AfterDoorStateChange(NavMeshDoorLink __instance, EDoorState nextstate)
        {
            if (Rooms.Count == 0 || nextstate == EDoorState.Locked)
            {
                return;
            }
            try
            {
                Door door = __instance.Door;
                if (door == null)
                {
                    return;
                }
                foreach (Room room in Rooms)
                {
                    if (room.Failed || room.Door == null || room.Door.Pointer != door.Pointer)
                    {
                        continue;
                    }
                    if (room.Live)
                    {
                        room.CheckAt = Time.time + RecheckSeconds;
                    }
                    else if (!LockedAcross(room))
                    {
                        Activate(room, "door " + nextstate);
                    }
                }
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError("Room floors (door change): " + ex);
            }
        }

        // Doors opened some other way (no link, a breach, another mod): checked twice a second.
        internal static void Tick()
        {
            if (Rooms.Count == 0 || Time.time < _next)
            {
                return;
            }
            _next = Time.time + TickSeconds;
            if (Singleton<GameWorld>.Instance != _world)
            {
                Clear();
                return;
            }
            foreach (Room room in Rooms)
            {
                if (room.Failed || room.Door == null)
                {
                    continue;
                }
                if (!room.Live && room.Door.DoorState != EDoorState.Locked && !LockedAcross(room))
                {
                    Activate(room, "door " + room.Door.DoorState);
                }
                else if (room.Live && room.CheckAt > 0f && Time.time >= room.CheckAt)
                {
                    room.CheckAt = 0f;
                    string bad = Check(room, room.Outside, room.Inside);
                    if (bad != null)
                    {
                        // try the other link length once more, then give up on the room
                        Remove(room);
                        PathingFixesPlugin.Log.LogInfo($"Room floor {room.Id}: recheck failed ({bad}), door {room.Door.DoorState}");
                        room.Reach++;
                        Activate(room, "recheck");
                    }
                }
            }
        }

        private static string MapId()
        {
            string map = (Singleton<GameWorld>.Instance?.LocationId ?? "").ToLowerInvariant();
            if (map.StartsWith("factory4", StringComparison.Ordinal))
            {
                return "factory4_day";
            }
            return map.StartsWith("sandbox", StringComparison.Ordinal) ? "sandbox" : map;
        }

        private static void Load()
        {
            _world = Singleton<GameWorld>.Instance;
            string map = MapId();
            string dir = Path.Combine(Path.GetDirectoryName(typeof(RoomFloors).Assembly.Location) ?? "", "rooms");
            string list = Path.Combine(dir, map + "-rooms.json");
            if (map.Length == 0 || !File.Exists(list))
            {
                PathingFixesPlugin.Log.LogInfo($"Room floors: none for '{map}'");
                return;
            }
            var doors = new List<Door>();
            foreach (Door d in Object.FindObjectsOfType<Door>())
            {
                if (d != null)
                {
                    doors.Add(d);
                }
            }
            _doors = doors;
            int listed = 0, noDoor = 0, noData = 0;
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(list)))
            {
                foreach (JsonElement r in doc.RootElement.GetProperty("rooms").EnumerateArray())
                {
                    listed++;
                    string id = r.GetProperty("id").GetString();
                    JsonElement gates = r.GetProperty("gates");
                    if (gates.GetArrayLength() != 1)
                    {
                        // more than one doorway: not handled yet (one door decides when the room goes live)
                        noDoor++;
                        continue;
                    }
                    JsonElement g = gates[0];
                    var room = new Room
                    {
                        Id = id,
                        Center = r.TryGetProperty("goal", out JsonElement goal) && goal.ValueKind == JsonValueKind.Array ? Vec(goal) : Vec(r.GetProperty("center")),
                        Gate = Vec(g.GetProperty("mid")),
                        Dir = Vec(g.GetProperty("dir")).normalized,
                        In = Vec(g.GetProperty("in")),
                    };
                    if (g.GetProperty("out").ValueKind != JsonValueKind.Array)
                    {
                        noDoor++;
                        continue;
                    }
                    room.Out = Vec(g.GetProperty("out"));
                    room.Door = DoorAcross(room) ?? NearestDoor(doors, room.Gate);
                    if (room.Door == null)
                    {
                        // no door: the game left this floor out on purpose or by mistake; we can't tell, so leave it
                        noDoor++;
                        continue;
                    }
                    room.Data = Data(Path.Combine(dir, id + ".bundle"), id);
                    if (room.Data == null)
                    {
                        noData++;
                        continue;
                    }
                    Rooms.Add(room);
                }
            }
            int open = 0;
            foreach (Room room in Rooms)
            {
                if (room.Door.DoorState != EDoorState.Locked && !LockedAcross(room))
                {
                    open++;
                    Activate(room, "door " + room.Door.DoorState + " at start");
                }
            }
            PathingFixesPlugin.Log.LogInfo($"Room floors: '{map}' {listed} listed, {Rooms.Count} behind a door ({open} unlocked at start, the rest wait for their door), {noDoor} skipped (no single door), {noData} without data");
            TestCounters.Add("navmesh.rooms.listed", Rooms.Count);
        }

        private static Vector3 Vec(JsonElement a) => new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());

        private static Door NearestDoor(List<Door> doors, Vector3 gate)
        {
            Door best = null;
            float bestD = DoorSearch;
            foreach (Door d in doors)
            {
                Vector3 p = d.transform.position;
                if (Mathf.Abs(p.y - gate.y) > 2.5f)
                {
                    continue;
                }
                // the hinge sits at one side of the doorway; the leaf's middle is about half a door's width from it
                float dist = Mathf.Min(Flat(p - gate), Flat(LeafMiddle(d) - gate));
                if (dist < bestD)
                {
                    bestD = dist;
                    best = d;
                }
            }
            return best;
        }

        private static List<Door> _doors = new List<Door>();
        private static int _playerLayer = -2;

        private static int PlayerLayer => _playerLayer != -2 ? _playerLayer : (_playerLayer = LayerMask.NameToLayer("Player"));

        // The door whose leaf a ray along the doorway link hits (knee and chest height); a locked one first.
        private static Door DoorAcross(Room room)
        {
            Door found = null;
            foreach (Door d in DoorsAcross(room))
            {
                if (found == null || d.DoorState == EDoorState.Locked)
                {
                    found = d;
                }
            }
            return found;
        }

        private static bool LockedAcross(Room room)
        {
            foreach (Door d in DoorsAcross(room))
            {
                if (d.DoorState == EDoorState.Locked)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Door> DoorsAcross(Room room)
        {
            var list = new List<Door>();
            Vector3 from = room.Out - room.Dir * 0.3f, to = room.In + room.Dir * 0.3f;
            foreach (float h in new[] { 0.5f, 1.3f })
            {
                Vector3 a = from + Vector3.up * h, b = to + Vector3.up * h;
                foreach (RaycastHit hit in Physics.RaycastAll(a, b - a, Vector3.Distance(a, b), -1, QueryTriggerInteraction.Ignore))
                {
                    Door d = hit.collider != null ? DoorOf(hit.collider, hit.point) : null;
                    if (d != null && !list.Contains(d))
                    {
                        list.Add(d);
                    }
                }
            }
            return list;
        }

        // The door a collider belongs to: a Door above it, or a door whose name starts the collider's name
        // (leaves like "..._Door_COLLIDER" sit beside their Door, not under it) within 2 m of the hit.
        private static Door DoorOf(Collider c, Vector3 at)
        {
            Door up = c.GetComponentInParent<Door>();
            if (up != null)
            {
                return up;
            }
            string name = c.name ?? "";
            Door best = null;
            float bestD = 2f;
            foreach (Door d in _doors)
            {
                if (d == null || string.IsNullOrEmpty(d.name) || !name.StartsWith(d.name, StringComparison.Ordinal))
                {
                    continue;
                }
                float dist = Vector3.Distance(d.transform.position, at);
                if (dist < bestD)
                {
                    bestD = dist;
                    best = d;
                }
            }
            return best;
        }

        private static Vector3 LeafMiddle(Door d)
        {
            foreach (Collider c in d.GetComponentsInChildren<Collider>(true))
            {
                if (c != null && !c.isTrigger)
                {
                    return c.bounds.center;
                }
            }
            return d.transform.position;
        }

        private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        // Bundles hold the same internal file name, so each is unloaded (assets kept) before the next loads.
        private static NavMeshData Data(string file, string id)
        {
            if (Cache.TryGetValue(id, out NavMeshData cached) && cached != null)
            {
                return cached;
            }
            if (!File.Exists(file))
            {
                return null;
            }
            AssetBundle bundle = AssetBundle.LoadFromFile(file);
            if (bundle == null)
            {
                return null;
            }
            NavMeshData found = null;
            foreach (Object asset in bundle.LoadAllAssets())
            {
                found ??= asset?.TryCast<NavMeshData>();
            }
            bundle.Unload(false);
            if (found != null)
            {
                // nothing in the scene holds it: keep a RAM clean (UnloadUnusedAssets) from destroying it mid-raid
                found.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                Cache[id] = found;
            }
            return found;
        }

        private static void Activate(Room room, string why)
        {
            string bad = "no link length left";
            for (; room.Reach < LinkPush.Length; room.Reach++)
            {
                bad = TryAdd(room, LinkPush[room.Reach]);
                if (bad == null)
                {
                    room.CheckAt = Time.time + RecheckSeconds;
                    PathingFixesPlugin.Log.LogInfo($"Room floor {room.Id} added ({why}, door {room.Door.name}, link try {room.Reach + 1})");
                    TestCounters.Add("navmesh.rooms.added");
                    return;
                }
                Remove(room);
            }
            Fail(room, bad);
        }

        private static string TryAdd(Room room, float push)
        {
            room.Mesh = NavMesh.AddNavMeshData(room.Data);
            if (!room.Mesh.valid)
            {
                return "navmesh refused the room floor";
            }
            room.Live = true;
            Vector3 outside = room.Out - room.Dir * push;
            Vector3 inside = room.In + room.Dir * push;
            if (!NavMesh.SamplePosition(outside, out NavMeshHit hitOut, 0.5f, NavMesh.AllAreas) ||
                !NavMesh.SamplePosition(inside, out NavMeshHit hitIn, 0.5f, NavMesh.AllAreas))
            {
                return "no floor at the doorway ends";
            }
            room.Outside = hitOut.position;
            room.Inside = hitIn.position;
            room.Link = NavMesh.AddLink(new NavMeshLinkData
            {
                startPosition = room.Outside,
                endPosition = room.Inside,
                width = 0f,
                costModifier = -1f,
                bidirectional = true,
                area = 0,
                agentTypeID = PathingApi.NavAgentType,
            });
            if (!room.Link.valid)
            {
                return "navmesh refused the doorway link";
            }
            return Check(room, room.Outside, room.Inside);
        }

        // Walkable for real: the corridor reaches the room's middle along the navmesh, and nothing solid but the door
        // stands across the link (knee and chest height). Paths that end short of the room count as failures.
        private static string Check(Room room, Vector3 outside, Vector3 inside)
        {
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(outside, inside, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            {
                return "doorway link doesn't join the floors (" + path.status + ")";
            }
            if (Length(path) > Vector3.Distance(outside, inside) + 2f)
            {
                return "doorway link not used by paths";
            }
            Vector3 from = outside;
            if (!NavMesh.SamplePosition(room.Center, out NavMeshHit hitMid, 0.6f, NavMesh.AllAreas))
            {
                return "no floor at the room's middle";
            }
            path = new NavMeshPath();
            if (!NavMesh.CalculatePath(from, hitMid.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            {
                var inner = new NavMeshPath();
                NavMesh.CalculatePath(inside, hitMid.position, NavMesh.AllAreas, inner);
                return $"corridor to room middle: {path.status} (doorway inside end to middle: {inner.status}; middle at {hitMid.position.x:0.0},{hitMid.position.y:0.0},{hitMid.position.z:0.0})";
            }
            foreach (float h in new[] { 0.5f, 1.3f })
            {
                Vector3 a = outside + Vector3.up * h, b = inside + Vector3.up * h;
                foreach (RaycastHit hit in Physics.RaycastAll(a, b - a, Vector3.Distance(a, b), -1, QueryTriggerInteraction.Ignore))
                {
                    Collider c = hit.collider;
                    // people, and volumes a body walks through (Lighthouse's Treatment zones): not in the way
                    if (c == null || c.GetComponentInParent<Player>() != null ||
                        (PlayerLayer >= 0 && Physics.GetIgnoreLayerCollision(PlayerLayer, c.gameObject.layer)))
                    {
                        continue;
                    }
                    // a door leaf in the way only counts while it is locked (a shut door is opened by the bot)
                    Door door = DoorOf(c, hit.point);
                    if (door != null)
                    {
                        if (door.DoorState == EDoorState.Locked)
                        {
                            return $"locked door {door.name} across the doorway";
                        }
                        continue;
                    }
                    if ((c.name ?? "").IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue; // door frame pieces
                    }
                    return $"blocked at {h:0.0} m by {c.name}";
                }
            }
            return null;
        }

        private static float Length(NavMeshPath path)
        {
            var c = path.corners;
            float len = 0f;
            for (int i = 1; i < c.Length; i++)
            {
                len += Vector3.Distance(c[i - 1], c[i]);
            }
            return len;
        }

        private static void Fail(Room room, string why)
        {
            Remove(room);
            room.Failed = true;
            PathingFixesPlugin.Log.LogWarning($"Room floor {room.Id} not added: {why} (door {room.Door?.name})");
            TestCounters.Add("navmesh.rooms.failed");
        }

        private static void Remove(Room room)
        {
            if (room.Link.valid)
            {
                NavMesh.RemoveLink(room.Link);
            }
            if (room.Mesh.valid)
            {
                NavMesh.RemoveNavMeshData(room.Mesh);
            }
            room.Link = default;
            room.Mesh = default;
            room.Live = false;
        }

        private static void Clear()
        {
            foreach (Room room in Rooms)
            {
                try
                {
                    Remove(room);
                }
                catch
                {
                    // the raid's navmesh is already gone
                }
            }
            Rooms.Clear();
            _world = null;
        }

        // Test and debug: rooms by state.
        internal static string Summary()
        {
            int live = 0, failed = 0;
            foreach (Room r in Rooms)
            {
                if (r.Live) live++;
                if (r.Failed) failed++;
            }
            return $"{Rooms.Count} rooms, {live} live, {failed} failed";
        }
    }
}
