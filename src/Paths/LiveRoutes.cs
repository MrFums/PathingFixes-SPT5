using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace PathingFixes.Paths
{
    // Bots ask BotPathFinderCorePoints for their routes, which works from points baked with the map and so knows
    // nothing of doors, links or floor added since. The answer comes from PathingApi's own path query instead, the
    // one other mods get, so bots and mods always agree on where a route goes.
    internal static class LiveRoutes
    {
        internal static void Hook(Harmony harmony)
        {
            var ask = AccessTools.Method(typeof(BotPathFinderCorePoints), nameof(BotPathFinderCorePoints.FindPath),
                new[] { typeof(Vector3), typeof(Vector3), typeof(Il2CppStructArray<Vector3>).MakeByRefType() });
            harmony.Patch(PathingFixesPlugin.Require(ask, "BotPathFinderCorePoints.FindPath"),
                prefix: new HarmonyMethod(typeof(LiveRoutes), nameof(Answer)));
        }

        // f, t and corners are the game's parameter names.
        public static bool Answer(Vector3 f, Vector3 t, out Il2CppStructArray<Vector3> corners, ref bool __result)
        {
            __result = PathingApi.TryRoute(f, t, out corners, out bool complete);
            TestCounters.Add(complete ? "navmesh.findpath.complete" : __result ? "navmesh.findpath.partial" : "navmesh.findpath.failed");
            return false;
        }
    }
}
