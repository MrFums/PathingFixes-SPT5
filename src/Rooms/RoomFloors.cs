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
    // rooms/<map>-rooms.json with its doorways). It is added only once a door of the room is unlocked, together with a
    // short link through that doorway, and kept only if a bot could really walk from the corridor to the room's middle
    // through it (checked with the navmesh and with rays at knee and chest height). A room can have several doorways:
    // each has its own door and link, so a door that is still locked stays shut in the navmesh from both sides. A
    // doorway that fails is taken out again and logged; the game's own navmesh is never changed.
    internal static class RoomFloors
    {
        private const float DoorSearch = 2.0f;     // m from the doorway to the door's hinge
        // The link's ends come from the room list (offline, from the exact meshes: "in" on the room's floor about 1.2 m
        // from the doorway, "out" on the game's floor about 1.2 m the other way). The second try moves both ends a
        // little further from the doorway, for an end that lies where the open door leaf carves the floor.
        private static readonly float[] LinkPush = { 0f, 0.5f };
        private const float RecheckSeconds = 1.5f;  // carving after a door moves settles over a few frames
        private const float TickSeconds = 0.25f, UnlockSettle = 0.5f, RetrySeconds = 2f;
        private const int TriesMore = 2;

        private sealed class Room
        {
            internal string Id;
            internal Vector3 Center;
            internal NavMeshData Data;
            internal NavMeshDataInstance Mesh;
            internal readonly List<Gate> Gates = new List<Gate>();

            internal bool Live
            {
                get
                {
                    foreach (Gate g in Gates)
                    {
                        if (g.Live) return true;
                    }
                    return false;
                }
            }
        }

        // One doorway of a room.
        private sealed class Gate
        {
            internal Room Room;
            internal string Name;
            internal Vector3 Mid, Dir, In, Out;
            internal Door Door;
            internal NavMeshLinkInstance Link;
            internal bool Live, Failed;
            internal int Reach, Tries;
            internal float CheckAt, AddAt;
            internal Vector3 Outside, Inside;
        }

        private static ConfigEntry<bool> _enabled;
        private static readonly List<Room> Rooms = new List<Room>();

        // One of this map's rooms is behind the door.
        internal static bool Has(Door door)
        {
            foreach (Room room in Rooms)
            {
                foreach (Gate gate in room.Gates)
                {
                    if (!gate.Failed && gate.Door != null && gate.Door.Id == door.Id) return true;
                }
            }
            return false;
        }

        private static readonly Dictionary<string, NavMeshData> Cache = new Dictionary<string, NavMeshData>();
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

        // A door has a new state (DoorWatch). A room behind it goes live a moment after the unlock: the cut on the locked
        // door is still in the navmesh for a few frames, and floor joined to it then would end at the hole.
        internal static void OnDoor(Door door, EDoorState now)
        {
            foreach (Room room in Rooms)
            {
                foreach (Gate gate in room.Gates)
                {
                    if (gate.Failed || gate.Door == null || gate.Door.Pointer != door.Pointer)
                    {
                        continue;
                    }
                    if (gate.Live)
                    {
                        gate.CheckAt = Time.time + RecheckSeconds;
                    }
                    else if (now != EDoorState.Locked)
                    {
                        gate.AddAt = Time.time + UnlockSettle;
                    }
                }
            }
        }

        // Also catches a second door in the same doorway, unlocked later than the room's own.
        internal static void Tick()
        {
            if (Rooms.Count == 0 || Time.time < _next && _next - Time.time <= TickSeconds)
            {
                return;
            }
            _next = Time.time + TickSeconds;
            foreach (Room room in Rooms)
            {
                foreach (Gate gate in room.Gates)
                {
                    if (gate.Failed || gate.Door == null)
                    {
                        continue;
                    }
                    if (!gate.Live && Time.time >= gate.AddAt && gate.Door.DoorState != EDoorState.Locked && !LockedAcross(gate))
                    {
                        Activate(gate, "door " + gate.Door.DoorState);
                    }
                    else if (gate.Live && gate.CheckAt > 0f && Time.time >= gate.CheckAt)
                    {
                        gate.CheckAt = 0f;
                        string bad = Check(gate, gate.Outside, gate.Inside);
                        if (bad != null)
                        {
                            // try the other link length once more, then give up on the doorway
                            Remove(gate);
                            PathingFixesPlugin.Log.LogInfo($"Room floor {gate.Name}: recheck failed ({bad}), door {gate.Door.DoorState}");
                            gate.Reach++;
                            Activate(gate, "recheck");
                        }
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
            if (map == "laboratory_dark")
            {
                return "laboratory"; // the same building
            }
            return map.StartsWith("sandbox", StringComparison.Ordinal) ? "sandbox" : map;
        }

        private static void Load()
        {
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
            int listed = 0, noDoor = 0, noData = 0, doorways = 0;
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(list)))
            {
                foreach (JsonElement r in doc.RootElement.GetProperty("rooms").EnumerateArray())
                {
                    listed++;
                    string id = r.GetProperty("id").GetString();
                    var room = new Room
                    {
                        Id = id,
                        Center = r.TryGetProperty("goal", out JsonElement goal) && goal.ValueKind == JsonValueKind.Array ? Vec(goal) : Vec(r.GetProperty("center")),
                    };
                    JsonElement gates = r.GetProperty("gates");
                    foreach (JsonElement g in gates.EnumerateArray())
                    {
                        if (g.GetProperty("out").ValueKind != JsonValueKind.Array)
                        {
                            continue;
                        }
                        var gate = new Gate
                        {
                            Room = room,
                            Name = gates.GetArrayLength() == 1 ? id : id + " doorway " + (room.Gates.Count + 1),
                            Mid = Vec(g.GetProperty("mid")),
                            Dir = Vec(g.GetProperty("dir")).normalized,
                            In = Vec(g.GetProperty("in")),
                            Out = Vec(g.GetProperty("out")),
                        };
                        gate.Door = DoorAcross(gate) ?? NearestDoor(doors, gate.Mid);
                        // no door: the game left this floor out on purpose or by mistake; we can't tell, so that
                        // doorway gets no link
                        if (gate.Door != null)
                        {
                            room.Gates.Add(gate);
                        }
                    }
                    if (room.Gates.Count == 0)
                    {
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
                    doorways += room.Gates.Count;
                }
            }
            int open = 0;
            foreach (Room room in Rooms)
            {
                foreach (Gate gate in room.Gates)
                {
                    if (gate.Door.DoorState != EDoorState.Locked && !LockedAcross(gate))
                    {
                        open++;
                        Activate(gate, "door " + gate.Door.DoorState + " at start");
                    }
                }
            }
            PathingFixesPlugin.Log.LogInfo($"Room floors: '{map}' {listed} listed, {Rooms.Count} behind {doorways} door(s) ({open} unlocked at start, the rest wait for their door), {noDoor} skipped (no door found), {noData} without data");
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
        private static Door DoorAcross(Gate gate)
        {
            Door found = null;
            foreach (Door d in DoorsAcross(gate))
            {
                if (found == null || d.DoorState == EDoorState.Locked)
                {
                    found = d;
                }
            }
            return found;
        }

        private static bool LockedAcross(Gate gate)
        {
            foreach (Door d in DoorsAcross(gate))
            {
                if (d.DoorState == EDoorState.Locked)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Door> DoorsAcross(Gate gate)
        {
            var list = new List<Door>();
            Vector3 from = gate.Out - gate.Dir * 0.3f, to = gate.In + gate.Dir * 0.3f;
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
        internal static Door DoorOf(Collider c, Vector3 at)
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

        // People, and volumes a body walks through.
        internal static bool WalkedThrough(Collider c) =>
            c.GetComponentInParent<Player>() != null || (PlayerLayer >= 0 && Physics.GetIgnoreLayerCollision(PlayerLayer, c.gameObject.layer));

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

        private static void Activate(Gate gate, string why)
        {
            string bad = "no link length left";
            for (; gate.Reach < LinkPush.Length; gate.Reach++)
            {
                bad = TryAdd(gate, LinkPush[gate.Reach]);
                if (bad == null)
                {
                    gate.CheckAt = Time.time + RecheckSeconds;
                    PathingFixesPlugin.Log.LogInfo($"Room floor {gate.Name} added ({why}, door {gate.Door.name}, link try {gate.Reach + 1})");
                    TestCounters.Add("navmesh.rooms.added");
                    return;
                }
                Remove(gate);
            }
            if (gate.Tries++ < TriesMore)
            {
                // The navmesh round a door that has just been unlocked can take longer to close up.
                gate.Reach = 0;
                gate.AddAt = Time.time + RetrySeconds;
                return;
            }
            Fail(gate, bad);
        }

        private static string TryAdd(Gate gate, float push)
        {
            Room room = gate.Room;
            if (!room.Mesh.valid)
            {
                room.Mesh = NavMesh.AddNavMeshData(room.Data);
            }
            if (!room.Mesh.valid)
            {
                return "navmesh refused the room floor";
            }
            gate.Live = true;
            Vector3 outside = gate.Out - gate.Dir * push;
            Vector3 inside = gate.In + gate.Dir * push;
            if (!NavMesh.SamplePosition(outside, out NavMeshHit hitOut, 0.5f, NavMesh.AllAreas) ||
                !NavMesh.SamplePosition(inside, out NavMeshHit hitIn, 0.5f, NavMesh.AllAreas))
            {
                return "no floor at the doorway ends";
            }
            gate.Outside = hitOut.position;
            gate.Inside = hitIn.position;
            gate.Link = NavMesh.AddLink(new NavMeshLinkData
            {
                startPosition = gate.Outside,
                endPosition = gate.Inside,
                width = 0f,
                costModifier = -1f,
                bidirectional = true,
                area = 0,
                agentTypeID = PathingApi.NavAgentType,
            });
            if (!gate.Link.valid)
            {
                return "navmesh refused the doorway link";
            }
            return Check(gate, gate.Outside, gate.Inside);
        }

        // Walkable for real: the corridor reaches the room's middle along the navmesh, and nothing solid but the door
        // stands across the link (knee and chest height). Paths that end short of the room count as failures.
        private static string Check(Gate gate, Vector3 outside, Vector3 inside)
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
            if (!NavMesh.SamplePosition(gate.Room.Center, out NavMeshHit hitMid, 0.6f, NavMesh.AllAreas))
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
                    if (c == null || WalkedThrough(c))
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

        private static void Fail(Gate gate, string why)
        {
            Remove(gate);
            gate.Failed = true;
            PathingFixesPlugin.Log.LogWarning($"Room floor {gate.Name} not added: {why} (door {gate.Door?.name})");
            TestCounters.Add("navmesh.rooms.failed");
        }

        // The doorway's link goes; the room's floor goes with its last live doorway.
        private static void Remove(Gate gate)
        {
            if (gate.Link.valid)
            {
                NavMesh.RemoveLink(gate.Link);
            }
            gate.Link = default;
            gate.Live = false;
            Room room = gate.Room;
            if (room.Mesh.valid && !room.Live)
            {
                NavMesh.RemoveNavMeshData(room.Mesh);
                room.Mesh = default;
            }
        }

        // Also at raid end (RaidEnd): nothing of the last map's doors is kept.
        internal static void Clear()
        {
            foreach (Room room in Rooms)
            {
                foreach (Gate gate in room.Gates)
                {
                    try
                    {
                        Remove(gate);
                    }
                    catch
                    {
                        // the raid's navmesh is already gone
                    }
                }
            }
            Rooms.Clear();
            _doors = new List<Door>();
        }

        // Test and debug: rooms by state.
        internal static string Summary()
        {
            int live = 0, failed = 0;
            foreach (Room r in Rooms)
            {
                if (r.Live) live++;
                foreach (Gate g in r.Gates)
                {
                    if (g.Failed) failed++;
                }
            }
            return $"{Rooms.Count} rooms, {live} live, {failed} doorway(s) failed";
        }
    }
}
