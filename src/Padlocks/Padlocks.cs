using System;
using System.Collections.Generic;
using CommonAssets.Scripts.Game.GameTriggers.Handlers;
using Comfort.Common;
using EFT;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.InventoryLogic;
using PathingFixes.Rooms;
using PathingFixes.Doors;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // 1.3 shootable padlocks: a locked door or crate whose padlock (a TriggerBallistic on the lock's BallisticCollider)
    // opens it when shot (HandlerInteractable) and hides the lock (HandlerGameObjectState). They have no key, and no bot
    // brain (vanilla, SAIN, COMET, ORBIT) knows about them, so bots either stall at the locked leaf or never route there.
    // Ported from the 4.1 Customs backport (FumsCustoms Padlocks.cs), same rules:
    //  - Padlocked doorways stay in the navmesh (the closed carver is off), so any bot may plan through one.
    //  - A bot that reaches a locked padlocked door from the padlock side unlocks it: padlock hidden, trigger spent,
    //    a shot sound from that bot's gun. Its own door logic opens it; if it hasn't 3 s later, the door is opened for it.
    //  - From the far side it is refused and the doorway is carved out of the navmesh for 90 s, so that bot re-plans.
    //    The far side never opens (no both-sides fallback, no timed force-unlock).
    //  - Anything else that unlocks a padlocked object (ORBIT opening a padlocked crate, a debug key) gets the same
    //    padlock removal and shot sound.
    //  - Most padlocked doorways have no navmesh through them at all (baked shut), so each gets a link through the
    //    doorway: one-way from the padlock side while padlocked (only padlock-side bots route to it), two-way once open.
    // Bots don't aim and fire at the lock: tried on 4.1, too fragile (stand points off the navmesh, bots walking off).
    internal static class Padlocks
    {
        internal sealed class Entry
        {
            internal WorldInteractiveObject Target;
            internal Door Door;
            internal TriggerBallistic Trigger;
            internal Collider Lock;
            internal readonly List<HandlerGameObjectState> States = new List<HandlerGameObjectState>();
            internal Bounds Leaf;
            internal NavMeshDoorLink Link;
            internal EDoorState LastState;
            internal Player Crosser;
            internal float OpenAt;
            internal float BlockUntil;
            internal Vector3? PadPos;
            internal Vector3? NormalCache;
            internal NavMeshLinkInstance Through;
            internal int ThroughMode;
            internal Vector3 ThroughA, ThroughB;   // 0 none, 1 one-way from the padlock side, 2 two-way, -1 no navmesh either side
            internal float SyncAt;                 // no new link before this: a carve just lifted, or the last link didn't join
            internal int SyncTries;
            internal DoorStrip Strip;              // floor through the doorway, for the few doors that need it

            internal string Name => Target.Id;
            internal bool IsDoor => Door != null;
            internal Vector3 LockPos => Lock != null ? Lock.bounds.center : Trigger.transform.position;
        }

        private const float SoundRange = 15f;
        private static readonly List<Entry> Empty = new List<Entry>();
        private static List<Entry> _entries;
        private static IntPtr _builtFor;

        // Doors whose padlock hangs in the door plane, so the mesh gives no side: the side it is shot from, by hand.
        // Old Gas <-> Customs: from the Old Gas side (east, +x). Ids as the 4.1 backport found them on the live 1.3 scene.
        private static readonly Dictionary<string, Vector3> SideOverride = new Dictionary<string, Vector3>
        {
            ["door_custom_AZS_old_00003"] = new Vector3(1f, 0f, 0f),
        };

        internal static List<Entry> Entries
        {
            get
            {
                var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                if (world == null)
                {
                    return Empty;
                }
                if (_entries == null || _builtFor != world.Pointer)
                {
                    if (_entries != null)
                    {
                        foreach (var old in _entries)
                        {
                            RemoveThrough(old);
                            DropStrip(old);
                        }
                    }
                    _builtFor = world.Pointer;
                    _entries = Build();
                }
                return _entries;
            }
        }

        // Raid end (RaidEnd): the last map's doors, crates and links are let go.
        internal static void Clear()
        {
            if (_entries != null)
            {
                foreach (var e in _entries)
                {
                    RemoveThrough(e);
                    DropStrip(e);
                }
            }
            _entries = null;
            _builtFor = IntPtr.Zero;
        }

        internal static Entry Find(WorldInteractiveObject target)
        {
            if (target == null)
            {
                return null;
            }
            foreach (var e in Entries)
            {
                if (e.Target != null && e.Target.Pointer == target.Pointer)
                {
                    return e;
                }
            }
            return null;
        }

        private static List<Entry> Build()
        {
            var list = new List<Entry>();
            try
            {
                var byId = new Dictionary<string, WorldInteractiveObject>();
                foreach (var wio in UnityEngine.Object.FindObjectsOfType<WorldInteractiveObject>(true))
                {
                    if (wio != null && !string.IsNullOrEmpty(wio.Id))
                    {
                        byId[wio.Id] = wio;
                    }
                }
                var handlers = new Dictionary<string, List<BaseTriggerHandler>>();
                foreach (var h in UnityEngine.Object.FindObjectsOfType<BaseTriggerHandler>(true))
                {
                    string id = h?._triggerId;
                    if (string.IsNullOrEmpty(id))
                    {
                        continue;
                    }
                    if (!handlers.TryGetValue(id, out var hs))
                    {
                        handlers[id] = hs = new List<BaseTriggerHandler>();
                    }
                    hs.Add(h);
                }
                foreach (var trigger in UnityEngine.Object.FindObjectsOfType<TriggerBallistic>(true))
                {
                    string id = trigger?._triggerId;
                    if (string.IsNullOrEmpty(id) || !handlers.TryGetValue(id, out var hs))
                    {
                        continue;
                    }
                    WorldInteractiveObject target = null;
                    foreach (var h in hs)
                    {
                        var opener = h.TryCast<HandlerInteractable>();
                        if (opener == null)
                        {
                            continue;
                        }
                        target = opener._interactable;
                        if (target == null && !string.IsNullOrEmpty(opener._interactableId))
                        {
                            byId.TryGetValue(opener._interactableId, out target);
                        }
                        if (target != null)
                        {
                            break;
                        }
                    }
                    if (target == null)
                    {
                        continue;
                    }
                    var entry = new Entry
                    {
                        Target = target,
                        Door = target.TryCast<Door>(),
                        Trigger = trigger,
                        Lock = trigger._targetCollider != null ? trigger._targetCollider.GetComponent<Collider>() : null,
                        LastState = target.DoorState,
                    };
                    foreach (var h in hs)
                    {
                        var state = h.TryCast<HandlerGameObjectState>();
                        if (state != null)
                        {
                            entry.States.Add(state);
                        }
                    }
                    bool any = false;
                    foreach (var c in target.GetComponentsInChildren<Collider>())
                    {
                        if (c == null || c.isTrigger)
                        {
                            continue;
                        }
                        if (any)
                        {
                            entry.Leaf.Encapsulate(c.bounds);
                        }
                        else
                        {
                            entry.Leaf = c.bounds;
                            any = true;
                        }
                    }
                    if (!any)
                    {
                        entry.Leaf = new Bounds(target.transform.position, Vector3.one);
                    }
                    list.Add(entry);
                }
                var names = new List<string>();
                foreach (var e in list)
                {
                    names.Add($"{e.Name} ({(e.IsDoor ? "door" : "crate")}, {e.Target.DoorState}{(e.Trigger._isDone ? ", shot" : "")})");
                }
                PathingFixesPlugin.Log.LogInfo($"Padlocks: {list.Count} padlocked object(s): {string.Join(", ", names)}");
                TestCounters.Add("navmesh.padlocks", list.Count);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Padlocks: listing failed, padlocks are left to the game: {ex}");
            }
            return list;
        }

        internal static bool WasShot(Entry e) => e.Trigger == null || e.Trigger._isDone;

        // Padlocked and still locked: the state bots care about.
        internal static bool IsLive(Entry e) => e.Target != null && e.Target.DoorState == EDoorState.Locked && !WasShot(e);

        // The doorway's cut: on = no navmesh through the door.
        internal static void Block(Entry e, bool on)
        {
            if (e.Door == null)
            {
                return;
            }
            if (!on && Barriers.IsUp(e.Door))
            {
                // Carving changes reach the navmesh a frame or more later. A link sampled now would snap its far end
                // outside the hole that is still there, a spot it never joins (Pump Station on Customs).
                e.SyncAt = Time.time + CarveSettle;
            }
            Barriers.Set(e.Door, on);
        }

        private const float CarveSettle = 1f;
        private const int SyncTriesMax = 5;

        // The link through a padlocked doorway: one-way (padlock side to far side) while padlocked, two-way after.
        internal static void SyncThrough(Entry e)
        {
            if (!e.IsDoor || e.ThroughMode < 0)
            {
                return;
            }
            int want = IsLive(e) ? 1 : 2;
            if (e.ThroughMode == want || Time.time < e.SyncAt)
            {
                return;
            }
            RemoveThrough(e);
            var n = Normal(e);
            var c = e.Leaf.center;
            c.y = e.Leaf.min.y + 0.3f;
            if (DoorStrip.For(e.Name))
            {
                SyncStrip(e, want, c, n);
                return;
            }
            bool padOk = Beside(c, n, out var pad, out string padWhy), farOk = Beside(c, -n, out var far, out string farWhy);
            if (!padOk || !farOk)
            {
                e.ThroughMode = -1;
                if (RoomFloors.Has(e.Door))
                {
                    Event(e, "its room gets floor and a link once the door opens (room floors)");
                    return;
                }
                Event(e, $"no navmesh beside the doorway at {e.Leaf.center.x:0.0},{e.Leaf.center.y:0.0},{e.Leaf.center.z:0.0}, no link through it (padlock side: {padWhy}; far side: {farWhy})");
                return;
            }
            var data = new NavMeshLinkData
            {
                startPosition = pad.position,
                endPosition = far.position,
                width = 0.6f,
                costModifier = -1f,
                bidirectional = want == 2,
                area = 0,
                agentTypeID = PathingApi.NavAgentType,
            };
            e.ThroughA = pad.position;
            e.ThroughB = far.position;
            e.Through = NavMesh.AddLink(data);
            if (!e.Through.valid)
            {
                e.ThroughMode = -1;
                Event(e, "link through the doorway refused by the navmesh");
                return;
            }
            e.ThroughMode = want;
            if (!Carries(pad.position, far.position))
            {
                // valid but not joined to the mesh: drop it and try again shortly
                RemoveThrough(e);
                e.SyncTries++;
                if (e.SyncTries >= SyncTriesMax)
                {
                    e.ThroughMode = -1;
                    Event(e, $"link through the doorway never joined the navmesh after {SyncTriesMax} tries");
                    return;
                }
                e.SyncAt = Time.time + 2f;
                return;
            }
            e.SyncTries = 0;
            Event(e, $"link through the doorway: {(want == 1 ? "one-way from the padlock side" : "two-way")}");
        }

        private static void SyncStrip(Entry e, int want, Vector3 door, Vector3 front)
        {
            string why = null;
            e.Strip ??= DoorStrip.Make(door, front, out why);
            if (e.Strip != null)
            {
                e.ThroughA = e.Strip.Outside;
                e.ThroughB = e.Strip.Inside;
                if (!e.Strip.Join(want == 2))
                {
                    why = "a link was refused";
                }
                else if (!Carries(e.ThroughA, e.ThroughB))
                {
                    why = "no path over it: " + e.Strip.Why();
                }
            }
            if (why == null)
            {
                e.ThroughMode = want;
                e.SyncTries = 0;
                Event(e, $"floor through the doorway: {(want == 1 ? "one-way from the padlock side" : "two-way")}");
                return;
            }
            DropStrip(e);
            e.SyncTries++;
            e.SyncAt = Time.time + 2f;
            if (e.SyncTries >= SyncTriesMax)
            {
                e.ThroughMode = -1;
                Event(e, $"no floor through the doorway after {SyncTriesMax} tries: {why}");
            }
        }

        private static void DropStrip(Entry e)
        {
            e.Strip?.Remove();
            e.Strip = null;
        }

        // Navmesh on one side of a doorway: right beside it, or up to 3 m straight out when the floor by the door was left
        // out, as long as a body can walk there from the door in a straight line. The reason is for the log.
        private static readonly float[] Out = { 1.2f, 1.8f, 2.4f, 3f };

        private static bool Beside(Vector3 door, Vector3 way, out NavMeshHit at, out string why)
        {
            why = "none within 3 m";
            at = default;
            foreach (float d in Out)
            {
                if (!NavMesh.SamplePosition(door + way * d, out at, d == Out[0] ? 1.0f : 0.8f, NavMesh.AllAreas))
                {
                    continue;
                }
                var to = at.position;
                if (Mathf.Abs(to.y + 0.3f - door.y) > 1f)
                {
                    why = $"only {to.y + 0.3f - door.y:+0.0;-0.0} m up or down";
                    continue;
                }
                if (d == Out[0])
                {
                    why = "ok";
                    return true;
                }
                string wall = InTheWay(door + way * 0.4f, to);
                if (wall == null)
                {
                    why = $"ok, {d:0.0} m out";
                    return true;
                }
                why = $"{d:0.0} m out, behind {wall}";
            }
            return false;
        }

        // Anything solid between two floor spots, at knee and chest height (door leaves don't count).
        private static string InTheWay(Vector3 from, Vector3 to)
        {
            int player = LayerMask.NameToLayer("Player");
            from.y = to.y;
            foreach (float h in new[] { 0.5f, 1.3f })
            {
                Vector3 a = from + Vector3.up * h, b = to + Vector3.up * h;
                foreach (RaycastHit hit in Physics.RaycastAll(a, b - a, Vector3.Distance(a, b), -1, QueryTriggerInteraction.Ignore))
                {
                    var col = hit.collider;
                    if (col == null || col.GetComponentInParent<Player>() != null || col.GetComponentInParent<Door>() != null
                        || player >= 0 && Physics.GetIgnoreLayerCollision(player, col.gameObject.layer))
                    {
                        continue;
                    }
                    return col.name;
                }
            }
            return null;
        }

        // A path from the padlock side to the far side that takes the link (short), not a walk round or nothing.
        private static readonly NavMeshPath CheckPath = new NavMeshPath();

        private static bool Carries(Vector3 a, Vector3 b)
        {
            if (!NavMesh.CalculatePath(a, b, NavMesh.AllAreas, CheckPath) || CheckPath.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }
            var c = CheckPath.corners;
            float length = 0f;
            for (int k = 1; k < c.Length; k++)
            {
                length += Vector3.Distance(c[k - 1], c[k]);
            }
            return length <= Vector3.Distance(a, b) + 2f;
        }

        internal static void RemoveThrough(Entry e)
        {
            if (e.ThroughMode > 0 && e.Strip == null)
            {
                try
                {
                    NavMesh.RemoveLink(e.Through);
                }
                catch
                {
                }
            }
            e.ThroughMode = 0;
        }

        internal static void Event(Entry e, string message) => PathingFixesPlugin.Log.LogInfo($"Padlock {e.Name}: {message}");

        // The door's face normal, pointing to the padlock's side.
        internal static Vector3 Normal(Entry e)
        {
            if (e.NormalCache is Vector3 known)
            {
                return known;
            }
            var t = e.Target.transform;
            var n = Vector3.Cross(WorldInteractiveObject.GetRotationAxis(e.Target.DoorForward, t),
                                  WorldInteractiveObject.GetRotationAxis(e.Target.DoorAxis, t));
            n.y = 0f;
            n.Normalize();
            if (SideOverride.TryGetValue(e.Name, out var dir))
            {
                n = Vector3.Dot(dir, n) >= 0f ? n : -n;
            }
            else if (Vector3.Dot(PadPos(e) - e.Leaf.center, n) < 0f)
            {
                n = -n;
            }
            e.NormalCache = n;
            return n;
        }

        // > 0 padlock side, < 0 far side.
        internal static float SideOf(Entry e, Vector3 pos) => Vector3.Dot(pos - e.Leaf.center, Normal(e));

        internal static Vector3 PadPos(Entry e)
        {
            if (e.PadPos is Vector3 known)
            {
                return known;
            }
            bool any = false;
            Bounds b = default;
            foreach (var st in e.States)
            {
                var objects = st != null ? st._controlledGameObjects : null;
                if (objects == null)
                {
                    continue;
                }
                foreach (var go in objects)
                {
                    if (go == null)
                    {
                        continue;
                    }
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null)
                        {
                            continue;
                        }
                        if (any)
                        {
                            b.Encapsulate(r.bounds);
                        }
                        else
                        {
                            b = r.bounds;
                            any = true;
                        }
                    }
                }
            }
            // a hidden padlock's renderer bounds can be empty: fall back to the lock's collider
            var pos = any && b.size.sqrMagnitude >= 1e-6f ? b.center : e.LockPos;
            e.PadPos = pos;
            return pos;
        }

        internal static void ShowPadlock(Entry e, bool on)
        {
            foreach (var s in e.States)
            {
                var objects = s != null ? s._controlledGameObjects : null;
                if (objects == null)
                {
                    continue;
                }
                foreach (var go in objects)
                {
                    if (go != null)
                    {
                        go.SetActive(on ? !s._targetState : s._targetState);
                    }
                }
            }
        }

        // Left Locked without its padlock being shot (a bot here, ORBIT on a crate, a debug key): padlock off, trigger
        // spent, and a shot heard from the nearest bot's gun.
        internal static void Popped(Entry e, Player opener)
        {
            e.Trigger._isDone = true;
            e.BlockUntil = 0f;
            Block(e, false);
            ShowPadlock(e, false);
            var who = PlayShotSound(e);
            Event(e, "padlock removed" + (who != null ? $", shot sound from {who}'s gun" : ", no armed bot within 15 m for the shot sound"));
            TestCounters.Add("navmesh.padlocks.popped");
            PathingApi.RaisePadlockOpened(e.Target, opener);
        }

        private static string PlayShotSound(Entry e)
        {
            try
            {
                var world = Singleton<GameWorld>.Instance;
                if (world?.AllAlivePlayersList == null)
                {
                    return null;
                }
                var lockPos = e.LockPos;
                Player best = null;
                float bestSq = SoundRange * SoundRange;
                foreach (var p in world.AllAlivePlayersList)
                {
                    if (p == null || !p.IsAI || p.HandsController == null || p.HandsController.TryCast<Player.FirearmController>() == null)
                    {
                        continue;
                    }
                    float sq = (p.Position - lockPos).sqrMagnitude;
                    if (sq <= bestSq)
                    {
                        bestSq = sq;
                        best = p;
                    }
                }
                if (best == null)
                {
                    return null;
                }
                var fc = best.HandsController.TryCast<Player.FirearmController>();
                var weapon = fc.Weapon;
                Ammo ammo = null;
                var chambers = weapon?.Chambers;
                if (chambers != null)
                {
                    foreach (var slot in chambers)
                    {
                        ammo = slot?.ContainedItem?.TryCast<Ammo>();
                        if (ammo != null)
                        {
                            break;
                        }
                    }
                }
                ammo ??= weapon?.GetCurrentMagazine()?.FirstRealAmmo()?.TryCast<Ammo>();
                if (ammo == null || fc.WeaponSoundPlayer == null)
                {
                    return null;
                }
                var from = fc.FireportPosition;
                fc.PlayFireBulletSound(fc.WeaponSoundPlayer, ammo, from, (lockPos - from).normalized, false);
                return best.Profile.Nickname;
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogWarning("Padlock shot sound failed: " + ex.Message);
                return null;
            }
        }
    }

    // Drives the padlock rules every 0.25 s. Acts on any AI player, whatever brain runs it.
    internal static class PadlockWatcher
    {
        private const float Interval = 0.25f;
        private const float ArriveSq = 1.5f * 1.5f;
        private const float BlockSeconds = 90f;
        private static float _next;

        internal static void Tick()
        {
            if (Time.time < _next)
            {
                return;
            }
            _next = Time.time + Interval;
            if (!Singleton<GameWorld>.Instantiated)
            {
                return;
            }
            var world = Singleton<GameWorld>.Instance;
            var players = world?.AllAlivePlayersList;
            if (players == null || players.Count == 0)
            {
                return;
            }
            try
            {
                foreach (var e in Padlocks.Entries)
                {
                    if (e.Target == null)
                    {
                        continue;
                    }
                    var state = e.Target.DoorState;
                    if (e.LastState == EDoorState.Locked && state != EDoorState.Locked)
                    {
                        if (!Padlocks.WasShot(e))
                        {
                            // a bot from the padlock side (OpenAt set when it unlocked), or a mod or debug key
                            Padlocks.Popped(e, e.OpenAt > 0f ? e.Crosser : null);
                        }
                        else
                        {
                            // shot off by a player: the game already removed it
                            PathingApi.RaisePadlockOpened(e.Target, null);
                        }
                    }
                    else if (state == EDoorState.Locked && e.LastState != EDoorState.Locked && Padlocks.WasShot(e))
                    {
                        // relocked (debug key, test): the padlock is back
                        e.Trigger._isDone = false;
                        Padlocks.ShowPadlock(e, true);
                        Padlocks.Block(e, false);
                        Padlocks.Event(e, "relocked, padlock back");
                    }
                    e.LastState = state;
                    if (!e.IsDoor)
                    {
                        continue;
                    }
                    Padlocks.SyncThrough(e);
                    if (e.OpenAt > 0f && Time.time >= e.OpenAt)
                    {
                        e.OpenAt = 0f;
                        var b = e.Crosser;
                        if (b != null && b.HealthController.IsAlive && e.Door.DoorState == EDoorState.Shut
                            && e.Leaf.SqrDistance(b.Position + Vector3.up) < 4f)
                        {
                            try
                            {
                                e.Door.Interact(new InteractionResult(EInteractionType.Open));
                                Padlocks.Event(e, $"{b.Profile.Nickname} still at the shut door after 3 s: opened it for the bot");
                            }
                            catch (System.Exception ex)
                            {
                                // a patch on Door.Interact from another mod can throw here (SAIN's door sound patch
                                // did, with no interacting player), which leaves the door shut
                                Padlocks.Event(e, $"opening it for {b.Profile.Nickname} failed: {ex.GetBaseException().Message}");
                            }
                        }
                    }
                    if (e.BlockUntil > 0f && Time.time >= e.BlockUntil)
                    {
                        e.BlockUntil = 0f;
                        if (Padlocks.IsLive(e))
                        {
                            Padlocks.Block(e, false);
                            Padlocks.Event(e, "doorway back in the navmesh");
                        }
                    }
                    if (!Padlocks.IsLive(e))
                    {
                        continue;
                    }
                    foreach (var p in players)
                    {
                        if (p == null || !p.IsAI || e.Leaf.SqrDistance(p.Position + Vector3.up) > ArriveSq)
                        {
                            continue;
                        }
                        if (Padlocks.SideOf(e, p.Position) < 0f)
                        {
                            if (e.BlockUntil > Time.time)
                            {
                                continue;
                            }
                            e.BlockUntil = Time.time + BlockSeconds;
                            Padlocks.Block(e, true);
                            Padlocks.Event(e, $"{p.Profile.Nickname} reached it from the far side: refused, doorway out of the navmesh for {BlockSeconds:0} s");
                            TestCounters.Add("navmesh.padlocks.refused");
                            continue;
                        }
                        Padlocks.Event(e, $"{p.Profile.Nickname} reached it from the padlock side, unlocking");
                        TestCounters.Add("navmesh.padlocks.unlocked");
                        e.Crosser = p;
                        e.OpenAt = Time.time + 3f;
                        e.Target.Unlock();
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError("Padlock watcher: " + ex);
                _next = Time.time + 10f;
            }
        }
    }

    // For AI mods (ORBIT reads it by reflection): which objects are padlocked, and from where a door may be opened.
    public static class PadlockApi
    {
        public static bool IsPadlocked(WorldInteractiveObject target)
        {
            var e = Padlocks.Find(target);
            return e != null && Padlocks.IsLive(e);
        }

        // Doors: only from the padlock side. Crates: from anywhere.
        public static bool CanOpenFrom(WorldInteractiveObject target, Vector3 position)
        {
            var e = Padlocks.Find(target);
            if (e == null || !Padlocks.IsLive(e))
            {
                return true;
            }
            return !e.IsDoor || Padlocks.SideOf(e, position) >= 0f;
        }

        // Every padlocked object this raid, shot or not (tests and tools).
        public static WorldInteractiveObject[] All()
        {
            var list = Padlocks.Entries;
            var all = new WorldInteractiveObject[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                all[i] = list[i].Target;
            }
            return all;
        }

        // A padlocked door's leaf centre and its padlock-side normal (tests and tools).
        public static bool TryGetDoorFrame(WorldInteractiveObject target, out Vector3 center, out Vector3 padlockSide)
        {
            var e = Padlocks.Find(target);
            center = default;
            padlockSide = default;
            if (e == null || !e.IsDoor)
            {
                return false;
            }
            center = e.Leaf.center;
            padlockSide = Padlocks.Normal(e);
            return true;
        }

        // Whether the doorway is out of the navmesh right now .
        public static bool IsDoorwayBlocked(WorldInteractiveObject target)
        {
            return Padlocks.Find(target)?.Door is { } door && Barriers.IsUp(door);
        }

        // The link through a padlocked doorway (tests): its two ends, and 1 one-way / 2 two-way, 0 none, -1 no navmesh.
        public static int ThroughLink(WorldInteractiveObject target, out Vector3 padlockEnd, out Vector3 farEnd)
        {
            var e = Padlocks.Find(target);
            padlockEnd = e?.ThroughA ?? default;
            farEnd = e?.ThroughB ?? default;
            return e?.ThroughMode ?? 0;
        }

        // The raid navmesh's agent type, for mods that add their own NavMesh links.
        public static int NavAgentType => PathingApi.NavAgentType;

        public static bool HasLink(WorldInteractiveObject target) => Padlocks.Find(target)?.Link != null;
    }
}
