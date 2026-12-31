using System;
using EFT;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // For any mod that patches or swaps the raid's navmesh, or adds its own NavMesh links (ORBIT).
    // Everything here is opt-in: nothing in PathingApi changes the game or another mod until a mod calls it.
    // The rest of the API is in src/Api (doors, events, no-go zones, paths, links, area blocks).
    public static partial class PathingApi
    {
        // Which API this build offers, for mods that find it by name. 1: NavAgentType, SetNavAgentType, DebugLines
        // (and PadlockApi). 2: door-link queries, events, no-go zones, path helpers, managed links, area blocks.
        // Not the mod's version.
        public static int ApiVersion => 2;

        // The agent type of the raid's live navmesh. Runtime links and queries must use it: maps differ (Reserve 0,
        // Customs 1479372276), and a link made for another agent type is valid but never joins the mesh.
        public static int NavAgentType { get; private set; }

        // A mod that swaps in its own navmesh calls this from a BotsController.Init prefix, after the swap. An emptied
        // stock mesh is still the largest and can report another type, so the guess made here would be wrong.
        public static void SetNavAgentType(int agentType)
        {
            NavAgentType = agentType;
        }

        // Draws a line in the debug view: from, to, colour, width (m).
        public delegate void LineSink(Vector3 from, Vector3 to, Color color, float width);

        // Raised while the debug view draws its links: the player's position, the squared range drawn, and where to draw.
        public static event Action<Vector3, float, LineSink> DebugLines;

        internal static void Hook(Harmony harmony)
        {
            // First, so a mod's own prefix (its navmesh swap) runs after this guess and can override it.
            harmony.Patch(
                PathingFixesPlugin.Require(AccessTools.Method(typeof(BotsController), nameof(BotsController.Init)), "BotsController.Init"),
                prefix: new HarmonyMethod(typeof(PathingApi), nameof(BeforeBotsInit)) { priority = Priority.First });
        }

        public static void BeforeBotsInit()
        {
            DoorLinksBuilt = false;
            try
            {
                NavAgentType = LargestMesh()?.buildSettings.agentTypeID ?? 0;
            }
            catch
            {
                NavAgentType = 0;
            }
        }

        internal static void RaiseDebugLines(Vector3 here, float rangeSq, LineSink draw)
        {
            var handlers = DebugLines;
            if (handlers == null)
            {
                return;
            }
            foreach (Action<Vector3, float, LineSink> h in handlers.GetInvocationList())
            {
                try
                {
                    h(here, rangeSq, draw);
                }
                catch (Exception ex)
                {
                    DebugLines -= h;
                    PathingFixesPlugin.Log.LogWarning($"Debug view: a mod's debug lines failed and were dropped: {ex.Message}");
                }
            }
        }

        // The map's main navmesh: the largest NavMeshData loaded.
        internal static NavMeshData LargestMesh()
        {
            NavMeshData best = null;
            float area = -1f;
            foreach (NavMeshData d in Resources.FindObjectsOfTypeAll<NavMeshData>())
            {
                if (d == null)
                {
                    continue;
                }
                Vector3 size = d.sourceBounds.size;
                if (size.x * size.z > area)
                {
                    area = size.x * size.z;
                    best = d;
                }
            }
            return best;
        }
    }
}
