using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using PathingFixes.Doors;
using PathingFixes.Paths;
using PathingFixes.Rooms;
using UnityEngine;

namespace PathingFixes
{
    // Pathing Fixes (SPT 5.0, game 1.3.5): lets bots path through the doors, padlocks and gates of the game's own navmesh.
    //  - Doors: door links for locked, breachable and padlocked doors; switch and exfil gates block until they open.
    //  - Paths: bot route requests are answered from the live navmesh, so they see the door links.
    //  - Padlocks: the 1.3 shootable padlocks on doors, crates and safes (PadlockApi for other mods).
    //  - Debug: an in-raid wireframe of the navmesh and its links (config [Debug] "Draw navmesh").
    //  - Fills and rooms: navmesh fills for holes in the game's navmesh (Shoreline, Woods, Interchange) and room floors
    //    for rooms the game's navmesh leaves out, added when their door unlocks. Everywhere else the game's navmesh stays.
    [BepInPlugin(Guid, Name, Version)]
    public class PathingFixesPlugin : BasePlugin
    {
        // ORBIT's BepInDependency and the RaidTest probes name this GUID.
        public const string Guid = "com.fums.pathingfixes";
        public const string Name = "Fums-PathingFixes";
        public const string Version = "1.0.0";

        internal static new ManualLogSource Log;

        public override void Load()
        {
            Log = base.Log;
            var harmony = new Harmony(Guid);
            try
            {
                // The raid's agent type is read before BotsController.Init (a mod that swaps the navmesh overrides it
                // through PathingApi.SetNavAgentType); the door links are built after it.
                PathingApi.Hook(harmony);
                // Navmesh fills swap the map's navmesh before BotsController.Init: before the door links and room
                // floors below are built on it.
                Fills.NavmeshFills.Bind(Config);
                Fills.NavmeshFills.Hook(harmony);
                Doorways.Hook(harmony);
                Gates.Hook(harmony);
                LiveRoutes.Hook(harmony);
                RoomFloors.Bind(Config);
                RoomFloors.Hook(harmony);
                NavmeshView.Bind(Config);
                ClassInjector.RegisterTypeInIl2Cpp<PathingFixesTicker>();
                AddComponent<PathingFixesTicker>();
            }
            catch (Exception ex)
            {
                Log.LogError($"{Name} failed to start: {ex}");
                throw;
            }
            Log.LogInfo($"{Name} {Version} loaded (doorways, gates, live routes, padlocks, room floors)");
        }

        // A game method this mod hooks must exist on this build; a missing one stops the load with its name.
        internal static MethodInfo Require(MethodInfo method, string what) =>
            method ?? throw new MissingMethodException($"{Name}: {what} not found on this game build");
    }

    // Per-frame work: the padlock rules and the debug view.
    public sealed class PathingFixesTicker : MonoBehaviour
    {
        public PathingFixesTicker(IntPtr pointer)
            : base(pointer) { }

        private void Update()
        {
            PadlockWatcher.Tick();
            // Links and area blocks other mods asked for (PathingApi): nothing to do until one does.
            try
            {
                Gates.Tick();
                ManagedLinks.Tick();
                AreaBlocks.Tick();
                RoomFloors.Tick();
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError("API links/blocks: " + ex);
            }
            NavmeshView.Tick();
        }
    }
}
