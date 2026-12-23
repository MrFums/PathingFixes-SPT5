using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // Navmesh links other mods ask for (PathingApi.AddLink), made the way Pathing Fixes makes its padlock links:
    // ends snapped to the navmesh, the raid's agent type, and a check that the link really joined the mesh (a short
    // path from start to end), retried a few times before it is given up. All of them go when the raid ends.
    // Nothing exists here until a mod calls AddLink.
    internal static class ManagedLinks
    {
        internal const int Pending = 1, Joined = 2, Failed = -1;
        private const int TriesMax = 5;
        private const float RetrySeconds = 2f;
        private const float SnapRadius = 1f;

        internal sealed class Link
        {
            internal int Id;
            internal string Owner;
            internal Vector3 Start, End;
            internal bool TwoWay;
            internal float Width;
            internal NavMeshLinkInstance Instance;
            internal bool Live;      // Instance is in the navmesh
            internal int State;
            internal int Tries;
            internal float RetryAt;
        }

        private static readonly Dictionary<int, Link> Links = new Dictionary<int, Link>();
        private static readonly NavMeshPath CheckPath = new NavMeshPath();
        private static int _nextId = 1;
        private static IntPtr _world;
        private static int _failedLogged;

        internal static IEnumerable<Link> All => Links.Values;

        internal static int Add(Vector3 start, Vector3 end, bool twoWay, float width, string owner)
        {
            IntPtr world = World();
            if (world == IntPtr.Zero)
            {
                PathingFixesPlugin.Log.LogWarning($"AddLink from {owner ?? "a mod"} refused: no raid");
                return 0;
            }
            if (_world != world)
            {
                Clear();
                _world = world;
            }
            if (!NavMesh.SamplePosition(start, out NavMeshHit a, SnapRadius, NavMesh.AllAreas)
                || !NavMesh.SamplePosition(end, out NavMeshHit b, SnapRadius, NavMesh.AllAreas))
            {
                LogFailed(owner, start, end, "no navmesh within 1 m of an end");
                return 0;
            }
            var link = new Link
            {
                Id = _nextId++,
                Owner = owner ?? "a mod",
                Start = a.position,
                End = b.position,
                TwoWay = twoWay,
                Width = width > 0f ? width : 0.6f,
                State = Pending,
            };
            Links[link.Id] = link;
            Try(link);
            return link.Id;
        }

        internal static bool Remove(int id)
        {
            if (!Links.TryGetValue(id, out var link))
            {
                return false;
            }
            Drop(link);
            Links.Remove(id);
            return true;
        }

        internal static int StateOf(int id) => Links.TryGetValue(id, out var link) ? link.State : 0;

        // Retries pending links, and removes them all when the raid ends.
        internal static void Tick()
        {
            if (Links.Count == 0)
            {
                return;
            }
            if (World() != _world)
            {
                Clear();
                return;
            }
            float now = Time.time;
            foreach (var link in Links.Values)
            {
                if (link.State == Pending && !link.Live && now >= link.RetryAt)
                {
                    Try(link);
                }
            }
        }

        private static void Try(Link link)
        {
            var data = new NavMeshLinkData
            {
                startPosition = link.Start,
                endPosition = link.End,
                width = link.Width,
                costModifier = -1f,
                bidirectional = link.TwoWay,
                area = 0,
                agentTypeID = PathingApi.NavAgentType,
            };
            link.Tries++;
            link.Instance = NavMesh.AddLink(data);
            if (!link.Instance.valid)
            {
                link.State = Failed;
                LogFailed(link.Owner, link.Start, link.End, "refused by the navmesh");
                return;
            }
            link.Live = true;
            if (Carries(link.Start, link.End))
            {
                link.State = Joined;
                return;
            }
            // valid but not joined to the mesh (a carve still settling, say): take it out and try again shortly
            Drop(link);
            if (link.Tries >= TriesMax)
            {
                link.State = Failed;
                LogFailed(link.Owner, link.Start, link.End, $"never joined the navmesh after {TriesMax} tries");
                return;
            }
            link.RetryAt = Time.time + RetrySeconds;
        }

        // A complete path from start to end that takes the link: no longer than the gap plus 2 m.
        private static bool Carries(Vector3 a, Vector3 b)
        {
            CheckPath.ClearCorners();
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

        private static void Drop(Link link)
        {
            if (!link.Live)
            {
                return;
            }
            link.Live = false;
            try
            {
                NavMesh.RemoveLink(link.Instance);
            }
            catch
            {
            }
        }

        private static void Clear()
        {
            foreach (var link in Links.Values)
            {
                Drop(link);
            }
            Links.Clear();
            _failedLogged = 0;
        }

        private static IntPtr World()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            return world != null ? world.Pointer : IntPtr.Zero;
        }

        // A mod may add hundreds of links: the first 20 failures a raid are named, the rest only counted.
        private static void LogFailed(string owner, Vector3 a, Vector3 b, string why)
        {
            _failedLogged++;
            if (_failedLogged <= 20)
            {
                PathingFixesPlugin.Log.LogInfo($"Link from {owner ?? "a mod"} {a} - {b}: {why}");
            }
            else if (_failedLogged == 21)
            {
                PathingFixesPlugin.Log.LogInfo("Links: more failures this raid are not logged");
            }
        }

        // Debug view: joined blue, pending white, failed grey.
        internal static void Draw(Vector3 here, float rangeSq, PathingApi.LineSink draw)
        {
            foreach (var link in Links.Values)
            {
                float dx = link.Start.x - here.x, dz = link.Start.z - here.z;
                if (dx * dx + dz * dz > rangeSq)
                {
                    continue;
                }
                Color c = link.State == Joined ? new Color(0.25f, 0.5f, 1f) : link.State == Pending ? Color.white : Color.grey;
                Vector3 a = link.Start, b = link.End;
                a.y += 0.35f;
                b.y += 0.35f;
                draw(a, b, c, 0.07f);
            }
        }
    }

    public static partial class PathingApi
    {
        // Adds a navmesh link from start to end (one-way unless twoWay), for bots to path across a gap the navmesh
        // misses (a vault, a ladder, a hole in a fence). Pathing Fixes snaps both ends onto the navmesh (within 1 m),
        // uses the raid's agent type, checks the link joins the mesh and retries it (5 tries, 2 s apart) before giving
        // up, draws it in the debug view and removes it when the raid ends. width: metres (0 or less: 0.6).
        // owner: your mod's name, for the log. Returns a handle (> 0), or 0 when refused (no raid, no navmesh near
        // an end). Main thread only.
        public static int AddLink(Vector3 start, Vector3 end, bool twoWay, float width, string owner)
        {
            try
            {
                return ManagedLinks.Add(start, end, twoWay, width, owner);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogWarning($"AddLink from {owner ?? "a mod"} failed: {ex.Message}");
                return 0;
            }
        }

        // Takes a link out of the navmesh. False if the handle is unknown (already removed, or a past raid's).
        public static bool RemoveLink(int handle)
        {
            try
            {
                return ManagedLinks.Remove(handle);
            }
            catch
            {
                return false;
            }
        }

        // 2 joined, 1 pending (being retried), -1 failed (never joined; not in the navmesh), 0 unknown handle.
        public static int LinkState(int handle) => ManagedLinks.StateOf(handle);
    }
}
