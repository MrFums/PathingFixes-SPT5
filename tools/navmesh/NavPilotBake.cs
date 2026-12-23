using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

// Bakes a map navmesh from sources exported by export.py (game colliders), then builds
// <map>-navmesh.bundle (one NavMeshData) for RaidTest's NavBake "bundle" mode.
// Batch: Unity -batchmode -projectPath <proj> -executeMethod NavPilotBake.Run -quit
// Env: NAVPILOT_IN (.bin), NAVPILOT_MAP (bundle name prefix), NAVPILOT_OUT (dir),
//      NAVPILOT_CENTER / NAVPILOT_SIZE ("x,y,z"), NAVPILOT_VOXEL, NAVPILOT_WORKERS.
public static class NavPilotBake
{
    static List<string> log = new List<string>();
    static string logPath;

    static void Log(string s)
    {
        log.Add(System.DateTime.Now.ToString("HH:mm:ss ") + s);
        Debug.Log("NavPilot: " + s);
        if (logPath != null) File.WriteAllLines(logPath, log);
    }

    static Vector3 V(string s)
    {
        var p = s.Split(',');
        return new Vector3(float.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture),
            float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture),
            float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture));
    }

    public static void Run()
    {
        string input = System.Environment.GetEnvironmentVariable("NAVPILOT_IN");
        string map = System.Environment.GetEnvironmentVariable("NAVPILOT_MAP");
        string outDir = System.Environment.GetEnvironmentVariable("NAVPILOT_OUT");
        Directory.CreateDirectory(outDir);
        logPath = Path.Combine(outDir, map + "-bake.log");
        try
        {
            var sources = new List<NavMeshBuildSource>();
            var counts = new int[6];
            using (var r = new BinaryReader(File.OpenRead(input)))
            {
                int nm = r.ReadInt32();
                var meshes = new Mesh[nm];
                long tris = 0;
                for (int i = 0; i < nm; i++)
                {
                    int nv = r.ReadInt32(), ni = r.ReadInt32();
                    var v = new Vector3[nv];
                    for (int k = 0; k < nv; k++) v[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var idx = new int[ni];
                    for (int k = 0; k < ni; k++) idx[k] = r.ReadInt32();
                    var m = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    m.vertices = v;
                    m.SetIndices(idx, MeshTopology.Triangles, 0, false);
                    meshes[i] = m;
                    tris += ni / 3;
                }
                Log($"meshes {nm}, triangles {tris}");
                int nt = r.ReadInt32();
                var terrains = new TerrainData[nt];
                for (int i = 0; i < nt; i++)
                {
                    int res = r.ReadInt32();
                    var size = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    int nh = r.ReadInt32();
                    var h = new float[res, res];
                    for (int z = 0; z < res; z++)
                        for (int x = 0; x < res; x++)
                            h[z, x] = r.ReadUInt16() / 32766f;
                    var holes = r.ReadBytes(nh);
                    var td = new TerrainData();
                    td.heightmapResolution = res;
                    td.size = size;
                    td.SetHeights(0, 0, h);
                    int zero = 0;
                    foreach (var b in holes) if (b == 0) zero++;
                    int hr = res - 1;
                    if (nh == hr * hr && zero > 0 && zero < nh / 2 && System.Environment.GetEnvironmentVariable("NAVPILOT_NOHOLES") == null)
                    {
                        var solid = new bool[hr, hr];
                        for (int z = 0; z < hr; z++)
                            for (int x = 0; x < hr; x++)
                                solid[z, x] = holes[z * hr + x] != 0;
                        td.SetHoles(0, 0, solid);
                    }
                    terrains[i] = td;
                    Log($"terrain {i}: res {res} size {size} holes {nh} zero {zero}");
                }
                int ns = r.ReadInt32();
                for (int i = 0; i < ns; i++)
                {
                    int shape = r.ReadInt32(), reference = r.ReadInt32(), area = r.ReadInt32();
                    var m = new Matrix4x4();
                    for (int k = 0; k < 16; k++) m[k] = r.ReadSingle(); // column-major, like Matrix4x4's indexer
                    var size = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var s = new NavMeshBuildSource { transform = m, area = area, size = size };
                    switch (shape)
                    {
                        case 0: s.shape = NavMeshBuildSourceShape.Mesh; s.sourceObject = meshes[reference]; break;
                        case 1: s.shape = NavMeshBuildSourceShape.Box; break;
                        case 2: s.shape = NavMeshBuildSourceShape.Sphere; break;
                        case 3: s.shape = NavMeshBuildSourceShape.Capsule; break;
                        case 4: s.shape = NavMeshBuildSourceShape.Terrain; s.sourceObject = terrains[reference]; break;
                        default: s.shape = NavMeshBuildSourceShape.ModifierBox; break;
                    }
                    counts[shape]++;
                    sources.Add(s);
                }
            }
            Log($"sources {sources.Count}: mesh {counts[0]} box {counts[1]} sphere {counts[2]} capsule {counts[3]} terrain {counts[4]} volume {counts[5]}");

            var settings = NavMesh.GetSettingsByID(0);
            // NAVPILOT_AGENT = "radius,height,slope,climb,minRegionArea" from the map's stock NavMeshData
            var ag = (System.Environment.GetEnvironmentVariable("NAVPILOT_AGENT") ?? "0.3,1.7,48,0.38,2").Split(',');
            System.Func<int, float> F = i => float.Parse(ag[i], System.Globalization.CultureInfo.InvariantCulture);
            settings.agentRadius = F(0);
            settings.agentHeight = F(1);
            settings.agentSlope = F(2);
            settings.agentClimb = F(3);
            settings.minRegionArea = F(4);
            settings.overrideVoxelSize = true;
            settings.voxelSize = float.Parse(System.Environment.GetEnvironmentVariable("NAVPILOT_VOXEL") ?? "0.07", System.Globalization.CultureInfo.InvariantCulture);
            settings.overrideTileSize = true;
            settings.tileSize = 256;
            settings.maxJobWorkers = uint.Parse(System.Environment.GetEnvironmentVariable("NAVPILOT_WORKERS") ?? "3");
            var bounds = new Bounds(V(System.Environment.GetEnvironmentVariable("NAVPILOT_CENTER")), V(System.Environment.GetEnvironmentVariable("NAVPILOT_SIZE")));
            Log($"baking: agent r {settings.agentRadius} h {settings.agentHeight} slope {settings.agentSlope} climb {settings.agentClimb} minRegion {settings.minRegionArea}, voxel {settings.voxelSize} workers {settings.maxJobWorkers} bounds {bounds.center} {bounds.size}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            if (data == null) { Log("FAILED: BuildNavMeshData returned null"); EditorApplication.Exit(2); return; }
            data.name = "NavMesh-Main" + map;
            Log($"built in {sw.Elapsed.TotalMinutes:F1} min");

            var inst = NavMesh.AddNavMeshData(data);
            var tri = NavMesh.CalculateTriangulation();
            double areaSum = 0;
            for (int i = 0; i + 2 < tri.indices.Length; i += 3)
            {
                var a = tri.vertices[tri.indices[i]]; var b = tri.vertices[tri.indices[i + 1]]; var c = tri.vertices[tri.indices[i + 2]];
                areaSum += Vector3.Cross(b - a, c - a).magnitude * 0.5;
            }
            Log($"navmesh: {tri.vertices.Length} verts, {tri.indices.Length / 3} tris, {areaSum:F0} m2");
            NavMesh.RemoveNavMeshData(inst);

            const string assetPath = "Assets/NavPilot/navmesh.asset";
            Directory.CreateDirectory("Assets/NavPilot");
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(data, assetPath);
            AssetDatabase.SaveAssets();
            string bundleName = map.ToLowerInvariant() + "-navmesh.bundle";
            var builds = new[] { new AssetBundleBuild { assetBundleName = bundleName, assetNames = new[] { assetPath } } };
            var manifest = BuildPipeline.BuildAssetBundles(outDir, builds, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            if (manifest == null) { Log("FAILED: bundle build"); EditorApplication.Exit(3); return; }
            Log("DONE " + Path.Combine(outDir, bundleName));
        }
        catch (System.Exception e)
        {
            Log("FAILED: " + e);
            EditorApplication.Exit(1);
        }
    }
}
