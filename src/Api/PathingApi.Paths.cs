using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // Path helpers: the same live-navmesh queries Pathing Fixes uses for bot routes, with the SPT 5.0 corner array
    // copied out to managed memory. Read-only. Main thread only (one shared NavMeshPath). No overloads, so each can
    // be found by name with GetMethod(name).
    public static partial class PathingApi
    {
        private static NavMeshPath _apiPath;

        // A path over every navmesh area. True when one exists (complete or partial); complete is false for a partial
        // path, which ends where the navmesh stops. corners: a new array (null when false).
        public static bool TryCalculatePath(Vector3 from, Vector3 to, out Vector3[] corners, out bool complete)
        {
            corners = null;
            complete = false;
            if (!Calculate(from, to))
            {
                return false;
            }
            var native = _apiPath.corners;
            int n = native != null ? native.Length : 0;
            corners = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                corners[i] = native[i];
            }
            complete = _apiPath.status == NavMeshPathStatus.PathComplete;
            return true;
        }

        // As TryCalculatePath, into a list the caller keeps (cleared first), so a hot caller allocates nothing new.
        public static bool TryCalculatePathInto(Vector3 from, Vector3 to, List<Vector3> corners, out bool complete)
        {
            complete = false;
            corners?.Clear();
            if (corners == null || !Calculate(from, to))
            {
                return false;
            }
            var native = _apiPath.corners;
            int n = native != null ? native.Length : 0;
            for (int i = 0; i < n; i++)
            {
                corners.Add(native[i]);
            }
            complete = _apiPath.status == NavMeshPathStatus.PathComplete;
            return true;
        }

        // The nearest navmesh point within radius metres (every area). False when there is none.
        public static bool SampleOnMesh(Vector3 position, float radius, out Vector3 onMesh)
        {
            onMesh = position;
            if (!(radius > 0f))
            {
                return false;
            }
            try
            {
                if (NavMesh.SamplePosition(position, out NavMeshHit hit, radius, NavMesh.AllAreas))
                {
                    onMesh = hit.position;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        // The length of a corner list, in metres.
        public static float PathLength(IReadOnlyList<Vector3> corners)
        {
            if (corners == null)
            {
                return 0f;
            }
            float length = 0f;
            for (int i = 1; i < corners.Count; i++)
            {
                // plain maths: Vector3 operators are bridge calls on IL2CPP
                Vector3 a = corners[i - 1], b = corners[i];
                float dx = b.x - a.x, dy = b.y - a.y, dz = b.z - a.z;
                length += (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            return length;
        }

        // The same query with the game's own corner array, for the bots' route requests.
        internal static bool TryRoute(Vector3 from, Vector3 to, out Il2CppStructArray<Vector3> corners, out bool complete)
        {
            bool found = Calculate(from, to);
            corners = found ? _apiPath.corners : null;
            complete = found && _apiPath.status == NavMeshPathStatus.PathComplete;
            return found;
        }

        private static bool Calculate(Vector3 from, Vector3 to)
        {
            try
            {
                _apiPath ??= new NavMeshPath();
                _apiPath.ClearCorners();
                return NavMesh.CalculatePath(from, to, NavMesh.AllAreas, _apiPath) && _apiPath.status != NavMeshPathStatus.PathInvalid;
            }
            catch
            {
                return false;
            }
        }
    }
}
