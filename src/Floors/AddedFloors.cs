using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace PathingFixes.Floors
{
    // Added floors: stairs, hallways and roofs the game's navmesh leaves out with no door in front of them, so neither
    // the rooms nor the fills cover them. floors/<map>-floors.json lists each one as flat pieces and ramps, the links that
    // join it to the floor around it, and the routes that must work once it's in. The navmesh is built from those pieces
    // at raid start, after the door links (a few ms each). The game's own navmesh is never changed.
    //
    // A floor only goes in if its check points are still where they were measured, so a game update that moves the
    // building switches it off. It's taken out again if one of its required routes never works.
    internal static class AddedFloors
    {
        private const int Mask = 0x20043A00;        // the layers the map's own navmesh was made from
        private const float CheckHeight = 0.22f;    // m a check point may be off
        private const float Edge = 0.1f;            // agent radius it's built with: the pieces are already where a bot's middle can go
        private const float Thick = 0.1f;
        private const float LinkWidth = 0.3f;
        private const float RouteSeconds = 2f;
        private const int RouteTries = 8;           // links that don't join at once are retried for about 10 s
        private const string Owner = "Pathing Fixes floors";

        private sealed class FloorList
        {
            public FloorData[] floors { get; set; }
        }

        private sealed class FloorData
        {
            public string id { get; set; }
            public float[] bounds { get; set; }     // min x, y, z, max x, y, z
            public float[][] checks { get; set; }
            public FlatPart[] flats { get; set; }
            public Ramp[] ramps { get; set; }
            public LinkData[] links { get; set; }
            public Route[] routes { get; set; }
        }

        private sealed class FlatPart
        {
            public float y { get; set; }
            public float[][] boxes { get; set; }    // x from, x to, z from, z to
        }

        private sealed class Ramp
        {
            public float[] from { get; set; }
            public float[] to { get; set; }
            public float width { get; set; }
        }

        private sealed class LinkData
        {
            public float[] from { get; set; }
            public float[] to { get; set; }
            public bool oneWay { get; set; }
        }

        private sealed class Route
        {
            public string name { get; set; }
            public float[] from { get; set; }
            public float[] to { get; set; }
            public float max { get; set; }          // m, 0: any length
            public bool required { get; set; }
        }

        private sealed class Floor
        {
            internal FloorData Data;
            internal NavMeshData Mesh;
            internal NavMeshDataInstance Instance;
            internal readonly List<int> Links = new List<int>();
            internal float CheckAt;
            internal int Tries;
        }

        private static ConfigEntry<bool> _enabled;
        private static readonly List<Floor> Live = new List<Floor>();

        internal static void Bind(ConfigFile config)
        {
            _enabled = config.Bind("Floors", "Added floors", true,
                "Give bots the stairs, hallways and roofs the game's navmesh leaves out (the resort's east wing on Shoreline). Takes effect next raid.");
        }

        internal static void Hook()
        {
            PathingApi.DoorLinksReady += Load;
        }

        private static void Load()
        {
            try
            {
                Clear();
                if (!_enabled.Value)
                {
                    return;
                }
                string map = (Singleton<GameWorld>.Instance?.LocationId ?? "").ToLowerInvariant();
                string file = Path.Combine(Path.GetDirectoryName(typeof(AddedFloors).Assembly.Location) ?? "", "floors", map + "-floors.json");
                if (map.Length == 0 || !File.Exists(file))
                {
                    return;
                }
                // in the file's order: a floor can join on to one before it
                foreach (FloorData data in JsonSerializer.Deserialize<FloorList>(File.ReadAllText(file)).floors)
                {
                    Add(data);
                }
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogError("Added floors failed to load, none added: " + ex);
                Clear();
            }
        }

        private static void Add(FloorData data)
        {
            foreach (float[] c in data.checks)
            {
                Vector3 at = Vec(c);
                if (!FloorBelow(at, 0.6f, out float y) || Mathf.Abs(y - at.y) > CheckHeight)
                {
                    PathingFixesPlugin.Log.LogWarning($"Added floor '{data.id}' not added: the floor at {at} isn't where it was measured (game update?)");
                    return;
                }
            }
            var clock = Stopwatch.StartNew();
            var floor = new Floor { Data = data };
            Live.Add(floor);
            if (!Build(floor))
            {
                PathingFixesPlugin.Log.LogWarning($"Added floor '{data.id}' not added: its navmesh could not be built");
                Remove(floor);
                Live.Remove(floor);
                return;
            }
            foreach (LinkData l in data.links)
            {
                floor.Links.Add(PathingApi.AddLink(Vec(l.from), Vec(l.to), !l.oneWay, LinkWidth, Owner));
            }
            floor.CheckAt = Time.time + RouteSeconds;
            PathingFixesPlugin.Log.LogInfo($"Added floor '{data.id}' built in {clock.ElapsedMilliseconds} ms, checking its routes");
        }

        private static bool Build(Floor floor)
        {
            FloorData data = floor.Data;
            NavMeshData largest = PathingApi.LargestMesh();
            if (largest == null)
            {
                return false;
            }
            NavMeshBuildSettings settings = largest.buildSettings;
            settings.agentTypeID = PathingApi.NavAgentType;
            settings.agentRadius = Edge;
            settings.minRegionArea = 0f;
            settings.overrideVoxelSize = true;
            settings.voxelSize = 0.05f;
            settings.overrideTileSize = true;
            settings.tileSize = 128;

            var sources = new Il2CppSystem.Collections.Generic.List<NavMeshBuildSource>();
            foreach (FlatPart part in data.flats)
            {
                foreach (float[] b in part.boxes)
                {
                    sources.Add(Box(new Vector3((b[0] + b[1]) / 2f, part.y - Thick / 2f, (b[2] + b[3]) / 2f), Quaternion.identity,
                        new Vector3(b[1] - b[0] + 2f * Edge, Thick, b[3] - b[2] + 2f * Edge)));
                }
            }
            foreach (Ramp r in data.ramps)
            {
                Vector3 from = Vec(r.from), to = Vec(r.to);
                Quaternion turn = Quaternion.LookRotation(to - from);
                sources.Add(Box((from + to) / 2f - turn * Vector3.up * (Thick / 2f), turn,
                    new Vector3(r.width + 2f * Edge, Thick, (to - from).magnitude + 2f * Edge)));
            }
            Bounds bounds = default;
            bounds.SetMinMax(new Vector3(data.bounds[0], data.bounds[1], data.bounds[2]), new Vector3(data.bounds[3], data.bounds[4], data.bounds[5]));
            floor.Mesh = new NavMeshData(settings.agentTypeID);
            // nothing in the scene holds it: keep a RAM clean (UnloadUnusedAssets, Fika's headless) from destroying it
            floor.Mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            if (!NavMeshBuilder.UpdateNavMeshData(floor.Mesh, settings, sources, bounds))
            {
                return false;
            }
            floor.Instance = NavMesh.AddNavMeshData(floor.Mesh);
            return floor.Instance.valid;
        }

        private static NavMeshBuildSource Box(Vector3 middle, Quaternion turn, Vector3 size) => new NavMeshBuildSource
        {
            shape = NavMeshBuildSourceShape.Box,
            size = size,
            transform = Matrix4x4.TRS(middle, turn, Vector3.one),
            area = 0,
        };

        // Checks each new floor's routes until they work or it runs out of tries. Nothing to do after that.
        internal static void Tick()
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                Floor floor = Live[i];
                if (floor.CheckAt <= 0f || Time.time < floor.CheckAt)
                {
                    continue;
                }
                bool all = true, needed = true;
                var said = new List<string>();
                foreach (Route r in floor.Data.routes)
                {
                    bool ok = Walk(r, out string result);
                    all &= ok;
                    needed &= ok || !r.required;
                    said.Add(r.name + " " + result);
                }
                string routes = string.Join(", ", said);
                if (!all && ++floor.Tries < RouteTries)
                {
                    floor.CheckAt = Time.time + RouteSeconds;
                    continue;
                }
                floor.CheckAt = 0f;
                if (all)
                {
                    PathingFixesPlugin.Log.LogInfo($"Added floor '{floor.Data.id}' works: {routes}");
                }
                else if (needed)
                {
                    PathingFixesPlugin.Log.LogWarning($"Added floor '{floor.Data.id}' only partly works, left in: {routes}");
                }
                else
                {
                    PathingFixesPlugin.Log.LogWarning($"Added floor '{floor.Data.id}' taken out again: {routes}");
                    Remove(floor);
                    Live.RemoveAt(i);
                }
            }
        }

        private static bool Walk(Route r, out string result)
        {
            if (!NavMesh.SamplePosition(Vec(r.from), out NavMeshHit a, 0.5f, NavMesh.AllAreas)
                || !NavMesh.SamplePosition(Vec(r.to), out NavMeshHit b, 0.5f, NavMesh.AllAreas))
            {
                result = "(no navmesh at one end)";
                return false;
            }
            bool found = PathingApi.TryCalculatePath(a.position, b.position, out Vector3[] corners, out bool complete);
            if (!found || !complete)
            {
                result = "(no full route)";
                return false;
            }
            float length = PathingApi.PathLength(corners);
            bool ok = r.max <= 0f || length <= r.max;
            result = ok ? $"{length:0} m" : $"(a {length:0} m detour)";
            return ok;
        }

        private static bool FloorBelow(Vector3 at, float above, out float y)
        {
            bool hit = Physics.Raycast(at + Vector3.up * above, Vector3.down, out RaycastHit h, above + 0.6f, Mask, QueryTriggerInteraction.Ignore);
            y = hit ? h.point.y : 0f;
            return hit;
        }

        private static Vector3 Vec(float[] a) => new Vector3(a[0], a[1], a[2]);

        internal static void Clear()
        {
            foreach (Floor floor in Live)
            {
                Remove(floor);
            }
            Live.Clear();
        }

        private static void Remove(Floor floor)
        {
            foreach (int link in floor.Links)
            {
                PathingApi.RemoveLink(link);
            }
            floor.Links.Clear();
            if (floor.Instance.valid)
            {
                NavMesh.RemoveNavMeshData(floor.Instance);
            }
            if (floor.Mesh != null)
            {
                Object.Destroy(floor.Mesh);
            }
            floor.Instance = default;
            floor.Mesh = null;
        }
    }
}