using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PathingFixes.Fills
{
    // Navmesh fills (2026-12-17). For a few maps the game's navmesh leaves out large areas players walk on (Shoreline's
    // fields and hills, Woods, Interchange's outskirts). fills/<map>-fill.bundle is the map's own navmesh with only
    // the hand-painted areas filled in from an offline rebake of the map's colliders: every stock tile kept as is, a
    // rebaked tile only where the paint adds floor joined to the play area, nothing inside BSG's blocker walls.
    //
    // Swapped in before BotsController.Init (after PathingApi's agent-type guess, before the door links and room floors
    // are built on it). Safe order: the manifest (fills/<map>-fill.json) must match the game's navmesh (name, agent
    // type, bounds, sample points on its floor), the bundle is added and its fill points must be found, and only then
    // is the game's data emptied in place (NavMesh.RemoveAllNavMeshData is a dead icall on this build). Any failure
    // before that keeps the game's navmesh untouched. A game update that changes the map's navmesh fails the manifest.
    internal static class NavmeshFills
    {
        private static readonly (string Id, string Name)[] Maps =
        {
            ("shoreline", "Shoreline"), ("woods", "Woods"), ("interchange", "Interchange"),
        };

        private const float PointsNeeded = 0.9f;   // share of manifest points that must be found
        private const float PointReach = 0.25f;    // m sideways from the recorded point
        private const float PointHeight = 1.5f;    // m up or down (detail mesh vs polygon centre)

        private static ConfigEntry<bool> _enabled, _darkLabs;
        private static readonly Dictionary<string, ConfigEntry<bool>> MapToggles = new Dictionary<string, ConfigEntry<bool>>();
        private static NavMeshDataInstance _instance;
        private static NavMeshData _added;
        // Every mesh this mod added (by native pointer): it is as large as the stock one and kept loaded, so a later
        // raid's "largest mesh" guess could pick it.
        private static readonly HashSet<IntPtr> Ours = new HashSet<IntPtr>();

        internal static string LiveMap { get; private set; }

        private sealed class Manifest
        {
            public string map { get; set; }
            public string stockName { get; set; }
            public int agentTypeID { get; set; }
            public float[] boundsCenter { get; set; }
            public float[] boundsExtent { get; set; }
            public float[][] stockPoints { get; set; }
            public float[][] fillPoints { get; set; }
        }

        internal static void Bind(ConfigFile config)
        {
            _enabled = config.Bind("Navmesh fills", "Navmesh fills", true,
                "Fill the large areas some maps' navmesh leaves out (Shoreline, Woods, Interchange), so bots can walk there. Takes effect next raid.");
            foreach (var (id, name) in Maps)
                MapToggles[id] = config.Bind("Navmesh fills", name, true, $"Use the navmesh fill on {name}. Takes effect next raid.");
            _darkLabs = config.Bind("Navmesh fills", "Blackout Labs", true,
                "Blackout Labs has no navmesh in the game. Give it normal Labs' one. Takes effect next raid.");
        }

        internal static void Hook(Harmony harmony)
        {
            var init = PathingFixesPlugin.Require(AccessTools.Method(typeof(BotsController), nameof(BotsController.Init)), "BotsController.Init");
            harmony.Patch(init, prefix: new HarmonyMethod(typeof(NavmeshFills), nameof(BeforeBotsInit)));
        }

        internal static bool IsOurs(NavMeshData data) => data != null && Ours.Contains(data.Pointer);

        public static void BeforeBotsInit()
        {
            int agentType = 0;
            try
            {
                Release();
                string map = MapId();
                NavMeshData stock = StockData();
                agentType = stock?.buildSettings.agentTypeID ?? 0;
                if (map == DarkLabs)
                {
                    agentType = AddMissing(map, agentType);
                    return;
                }
                if (!MapToggles.TryGetValue(map, out var toggle))
                {
                    return;
                }
                if (!_enabled.Value || !toggle.Value)
                {
                    PathingFixesPlugin.Log.LogInfo($"Navmesh fill: off for '{map}' in the config, the game's navmesh is used");
                    return;
                }
                string dir = Path.Combine(Path.GetDirectoryName(typeof(NavmeshFills).Assembly.Location) ?? "", "fills");
                string file = Path.Combine(dir, map + "-fill.bundle");
                string manifestFile = Path.Combine(dir, map + "-fill.json");
                if (!File.Exists(file) || !File.Exists(manifestFile))
                {
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: no fill files for '{map}', the game's navmesh is used");
                    return;
                }
                var clock = Stopwatch.StartNew();
                var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestFile));
                string why = Mismatch(stock, manifest);
                if (why != null)
                {
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' kept on the game's navmesh: {why}");
                    return;
                }
                int stockFound = Found(manifest.stockPoints);
                if (stockFound < Needed(manifest.stockPoints))
                {
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' kept on the game's navmesh: only {stockFound}/{manifest.stockPoints.Length} of its recorded floor points found (game navmesh changed?)");
                    return;
                }
                NavMeshData data = Load(file);
                if (data == null || data.buildSettings.agentTypeID != stock.buildSettings.agentTypeID)
                {
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' kept on the game's navmesh: {(data == null ? "bundle has no navmesh" : $"agent type {data.buildSettings.agentTypeID} in the bundle, {stock.buildSettings.agentTypeID} in the game")}");
                    return;
                }
                _instance = NavMesh.AddNavMeshData(data);
                if (!_instance.valid)
                {
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' kept on the game's navmesh: the fill could not be added");
                    return;
                }
                int fillFound = Found(manifest.fillPoints);
                if (fillFound < Needed(manifest.fillPoints))
                {
                    NavMesh.RemoveNavMeshData(_instance);
                    _instance = default;
                    PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' kept on the game's navmesh: only {fillFound}/{manifest.fillPoints.Length} fill points found after adding it");
                    return;
                }
                // Past this point the game's own data is gone for this raid: the fill holds every stock tile.
                bool emptied = NavMeshBuilder.UpdateNavMeshData(stock, stock.buildSettings,
                    new Il2CppSystem.Collections.Generic.List<NavMeshBuildSource>(), stock.sourceBounds);
                // nothing in the scene holds it: keep a RAM clean (UnloadUnusedAssets, Fika's headless) from destroying it
                data.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                _added = data;
                Ours.Add(data.Pointer);
                LiveMap = map;
                agentType = data.buildSettings.agentTypeID;
                int after = Found(manifest.stockPoints);
                string msg = $"Navmesh fill: '{map}' loaded in {clock.ElapsedMilliseconds} ms (stock '{stock.name}' emptied={emptied}; floor points {after}/{manifest.stockPoints.Length}, fill points {fillFound}/{manifest.fillPoints.Length})";
                if (after < Needed(manifest.stockPoints) || !emptied)
                    PathingFixesPlugin.Log.LogError(msg + ": CHECK FAILED after the swap");
                else
                    PathingFixesPlugin.Log.LogInfo(msg);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError($"Navmesh fill failed, the game's navmesh is kept unless it was already emptied: {ex}");
            }
            finally
            {
                // Always told: PathingApi's guess (the largest mesh) can pick a fill kept from an earlier raid.
                PathingApi.SetNavAgentType(agentType);
            }
        }

        // Blackout Labs ships without a navmesh at all (R_F, 2026-12-26). It is normal Labs' building, so it gets the
        // game's own navmesh from normal Labs, unchanged (tools/navmesh/labsdark.py). Left alone when floor is already
        // there: a game update that brings one, or another mod's (SAIN ZZAP loads one). Returns the agent type.
        private const string DarkLabs = "laboratory_dark";

        private static int AddMissing(string map, int agentType)
        {
            if (!_enabled.Value || !_darkLabs.Value)
            {
                PathingFixesPlugin.Log.LogInfo($"Navmesh fill: off for '{map}' in the config");
                return agentType;
            }
            string dir = Path.Combine(Path.GetDirectoryName(typeof(NavmeshFills).Assembly.Location) ?? "", "fills");
            string file = Path.Combine(dir, map + "-fill.bundle"), manifestFile = Path.Combine(dir, map + "-fill.json");
            if (!File.Exists(file) || !File.Exists(manifestFile))
            {
                PathingFixesPlugin.Log.LogWarning($"Navmesh fill: no navmesh files for '{map}'");
                return agentType;
            }
            var points = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestFile)).stockPoints;
            int before = Found(points);
            if (before > points.Length / 10)
            {
                PathingFixesPlugin.Log.LogInfo($"Navmesh fill: '{map}' already has a navmesh ({before}/{points.Length} floor points), left alone");
                return agentType;
            }
            NavMeshData data = Load(file);
            if (data == null)
            {
                PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' bundle has no navmesh");
                return agentType;
            }
            _instance = NavMesh.AddNavMeshData(data);
            int after = _instance.valid ? Found(points) : 0;
            if (after < Needed(points))
            {
                if (_instance.valid)
                {
                    NavMesh.RemoveNavMeshData(_instance);
                }
                _instance = default;
                PathingFixesPlugin.Log.LogWarning($"Navmesh fill: '{map}' navmesh doesn't fit, not used ({after}/{points.Length} floor points)");
                return agentType;
            }
            data.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            _added = data;
            Ours.Add(data.Pointer);
            LiveMap = map;
            PathingFixesPlugin.Log.LogInfo($"Navmesh fill: '{map}' has no navmesh of its own, normal Labs' added (floor points {after}/{points.Length})");
            return data.buildSettings.agentTypeID;
        }

        private static void Release()
        {
            if (_instance.valid)
            {
                NavMesh.RemoveNavMeshData(_instance);
            }
            _instance = default;
            if (_added != null)
            {
                _added.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
            }
            _added = null;
            LiveMap = null;
        }

        private static string Mismatch(NavMeshData stock, Manifest m)
        {
            if (stock == null) return "no game navmesh found";
            if (m == null) return "manifest unreadable";
            if (stock.name != m.stockName) return $"navmesh '{stock.name}', the fill was made for '{m.stockName}'";
            if (stock.buildSettings.agentTypeID != m.agentTypeID) return $"agent type {stock.buildSettings.agentTypeID}, the fill was made for {m.agentTypeID}";
            Bounds b = stock.sourceBounds;
            if (m.boundsCenter?.Length != 3 || m.boundsExtent?.Length != 3) return "manifest has no bounds";
            if (Vector3.Distance(b.center, new Vector3(m.boundsCenter[0], m.boundsCenter[1], m.boundsCenter[2])) > 0.05f
                || Vector3.Distance(b.extents, new Vector3(m.boundsExtent[0], m.boundsExtent[1], m.boundsExtent[2])) > 0.05f)
                return $"navmesh bounds {b.center}/{b.extents} differ from the fill's";
            if (m.stockPoints == null || m.stockPoints.Length == 0 || m.fillPoints == null || m.fillPoints.Length == 0) return "manifest has no check points";
            return null;
        }

        private static int Needed(float[][] points) => (int)Math.Ceiling(points.Length * PointsNeeded);

        private static int Found(float[][] points)
        {
            int found = 0;
            foreach (var p in points)
            {
                if (p == null || p.Length != 3) continue;
                var want = new Vector3(p[0], p[1], p[2]);
                if (NavMesh.SamplePosition(want, out var hit, PointHeight, NavMesh.AllAreas))
                {
                    var d = hit.position - want;
                    if (d.x * d.x + d.z * d.z <= PointReach * PointReach) found++;
                }
            }
            return found;
        }

        private static string MapId()
        {
            string map = (Singleton<GameWorld>.Instance?.LocationId ?? "").ToLowerInvariant();
            if (map.StartsWith("factory4")) return "factory4";
            return map.StartsWith("sandbox") ? "sandbox" : map;
        }

        // The map's own navmesh: the largest NavMeshData that isn't a fill this mod added in an earlier raid.
        private static NavMeshData StockData()
        {
            NavMeshData best = null;
            float area = -1f;
            foreach (NavMeshData d in Resources.FindObjectsOfTypeAll<NavMeshData>())
            {
                if (d == null || Ours.Contains(d.Pointer)) continue;
                Vector3 size = d.sourceBounds.size;
                if (size.x * size.z > area)
                {
                    area = size.x * size.z;
                    best = d;
                }
            }
            return best;
        }

        private static NavMeshData Load(string file)
        {
            AssetBundle bundle = AssetBundle.LoadFromFile(file);
            if (bundle == null) return null;
            NavMeshData found = null;
            foreach (Object asset in bundle.LoadAllAssets())
                found ??= asset?.TryCast<NavMeshData>();
            bundle.Unload(false);
            return found;
        }
    }
}
