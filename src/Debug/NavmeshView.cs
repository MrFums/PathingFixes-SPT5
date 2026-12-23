using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace PathingFixes
{
    // Debug view: draws the live navmesh around the player in raid, plus the links this mod and the game add.
    //
    // SPT 5.0's game has no NavMesh.CalculateTriangulation (the IL2CPP build left it out), so the navmesh is found the
    // way Satellite's scanner finds it: look down each square of ground (Physics.RaycastAll), and ask the navmesh
    // whether it lies on that surface (NavMesh.SamplePosition). The squares found are drawn as a wireframe that follows the
    // ground: faint green lines join neighbouring squares on the same floor, and a bright yellow line marks where the
    // navmesh ends. Only a square around the player is drawn, rebuilt a slice per frame as the player moves, so it shows
    // what bots can walk on right now: door carves, padlocked doorways, and any navmesh another mod swapped in.
    //
    // Lines:
    //   door links (the game's NavMeshDoorLink, ours included): along the door, red locked, yellow shut, green open;
    //   padlocks: a magenta post at the lock, and the through link: orange one-way, green two-way;
    //   links other mods draw through PathingApi.DebugLines, in the colours they choose.
    //   no-go floor: navmesh inside a switched-on minefield or sniper zone, where the game kills whoever walks in, is
    //   drawn red instead of green (the game's own BorderZone.IsInTriggerZone decides, spot by spot).
    //
    // Off by default; nothing is made until it is turned on (config [Debug] "Draw navmesh", which F12 can change in raid). Everything
    // it made is destroyed when it is turned off or the raid ends.
    internal static class NavmeshView
    {
        private static ConfigEntry<bool> _enabled;
        private static ConfigEntry<float> _radius;
        private static ConfigEntry<float> _tile;

        private const float Lift = 0.08f;           // lines sit this far above the ground, so they never hide in it
        private const float Climb = 0.6f;           // two hits on one square this close in height are the same floor
        private const float StepUp = 0.3f;          // neighbouring squares join when their height differs by at most
        private const float MaxRise = 1f;           // StepUp + MaxRise per metre apart (stairs rise up to about 1 m per m)
        private const int Layers = 4;               // floors kept per square, top first
        private const float OnSurface = 0.5f;       // a surface's navmesh is at most this far off it
        private const float LookAbove = 12f;        // surfaces looked for this far above the player ...
        private const float LookBelow = 15f;        // ... and below
        private const double BudgetMs = 1.5;        // sampling time per frame
        private const float RebuildMoved = 8f;      // m the player moves before the wireframe is made again
        private const float RebuildSeconds = 10f;   // and at most this long apart, so door carves and padlocks show
        private const int MaxHits = 16;
        private const float LinkSeconds = 1f;

        private static GameObject _root;
        private static Mesh _mesh;
        private static Material _material;
        private static string _shaderName;
        private static IntPtr _world;
        private static bool _failed;

        // the tile build in progress
        private static Vector3 _center;
        private static int _cells, _next;
        private static float _builtAt, _linksAt;
        private static bool _building;
        private static readonly List<Vector3> Verts = new List<Vector3>();
        private static readonly List<Color32> Colors = new List<Color32>();
        private static int _mask;
        private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> Hits = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(MaxHits);
        private static readonly Vector3[] HitY = new Vector3[MaxHits];
        private static readonly System.Diagnostics.Stopwatch Clock = new System.Diagnostics.Stopwatch();

        private static readonly List<LineRenderer> Lines = new List<LineRenderer>();
        private static int _linesUsed;

        private static readonly Color32 GridColor = new Color32(60, 255, 120, 150);
        private static readonly Color32 DiagColor = new Color32(60, 255, 120, 60);
        private static readonly Color32 EdgeColor = new Color32(255, 225, 40, 255);
        private static readonly Color32 NoGoColor = new Color32(255, 40, 40, 200);
        private static readonly Color32 NoGoDiagColor = new Color32(255, 40, 40, 90);
        private static bool[] _nogo = new bool[0];

        private static float[] _heights = new float[0];
        private static byte[] _layers = new byte[0];
        private static int _side;

        internal static void Bind(ConfigFile config)
        {
            _enabled = config.Bind("Debug", "Draw navmesh", false,
                "Draw the navmesh around you in raid as a wireframe (yellow where it ends) with door and padlock links. For testing; costs frames.");
            _radius = config.Bind("Debug", "Draw radius", 40f,
                new ConfigDescription("Metres round you that the navmesh is drawn.", new AcceptableValueRange<float>(10f, 100f)));
            _tile = config.Bind("Debug", "Draw tile size", 1f,
                new ConfigDescription("Metres per navmesh tile. Smaller is finer and slower.", new AcceptableValueRange<float>(0.5f, 2f)));
        }

        internal static void Tick()
        {
            if (_enabled == null)
            {
                return;
            }
            try
            {
                var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                var player = world?.MainPlayer;
                if (!_enabled.Value || world == null || player == null || _failed)
                {
                    Destroy();
                    return;
                }
                if (_root != null && _world != world.Pointer)
                {
                    Destroy();
                }
                if (_root == null && !Make(world))
                {
                    return;
                }

                var here = player.Position;
                if (!_building && (Flat(here - _center) > RebuildMoved * RebuildMoved || Time.time - _builtAt > RebuildSeconds))
                {
                    Begin(here);
                }
                if (_building)
                {
                    Step();
                }
                if (Time.time >= _linksAt)
                {
                    _linksAt = Time.time + LinkSeconds;
                    DrawLinks(here);
                }
            }
            catch (Exception ex)
            {
                // One error turns the view off for this session: a debug aid must never cost a raid.
                _failed = true;
                PathingFixesPlugin.Log.LogError($"Debug view stopped: {ex}");
                Destroy();
            }
        }

        private static bool Make(GameWorld world)
        {
            var shader = FindShader();
            if (shader == null)
            {
                _failed = true;
                return false;
            }
            _material = new Material(shader);
            Setup(_material);
            _root = new GameObject("Pathing Fixes debug view");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            var tiles = new GameObject("navmesh tiles");
            tiles.transform.SetParent(_root.transform, false);
            _mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            tiles.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = tiles.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _world = world.Pointer;
            _mask = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");
            _center = new Vector3(float.MaxValue, 0f, 0f);
            _building = false;
            _builtAt = -100f;
            _linksAt = 0f;
            PathingFixesPlugin.Log.LogInfo($"Debug view: drawing with shader '{_shaderName}', radius {_radius.Value} m, tiles {_tile.Value} m, {NoGoFloor.Current.Count} no-go zone(s)");
            return true;
        }

        // Shaders that draw vertex colours with transparency, best first. Shader.Find only finds shaders the build kept;
        // if none of these is there, the names that are get logged once, so one can be picked.
        private static readonly string[] ShaderNames =
        {
            "Hidden/Internal-Colored", "Sprites/Default", "Legacy Shaders/Particles/Alpha Blended", "Particles/Standard Unlit", "Unlit/Color", "GUI/Text Shader",
        };

        private static Shader FindShader()
        {
            foreach (var name in ShaderNames)
            {
                var s = Shader.Find(name);
                if (s != null)
                {
                    _shaderName = name;
                    return s;
                }
            }
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            var names = new List<string>();
            foreach (var s in all)
            {
                if (s == null)
                {
                    continue;
                }
                foreach (var want in ShaderNames)
                {
                    if (s.name == want)
                    {
                        _shaderName = want + " (loaded)";
                        return s;
                    }
                }
                names.Add(s.name);
            }
            names.Sort(StringComparer.Ordinal);
            PathingFixesPlugin.Log.LogWarning($"Debug view: no usable shader found; {names.Count} loaded: {string.Join(", ", names)}");
            return null;
        }

        private static void Setup(Material m)
        {
            // Internal-Colored's switches; other shaders ignore the ones they don't have.
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            m.SetInt("_Cull", (int)CullMode.Off);
            m.SetInt("_ZWrite", 0);
            m.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            m.renderQueue = 3100;
        }

        private static void Begin(Vector3 here)
        {
            // The grid sits on fixed world squares, so its lines stay put while the player walks.
            float tile = _tile.Value;
            _center = At((float)Math.Round(here.x / tile) * tile, here.y, (float)Math.Round(here.z / tile) * tile);
            _side = (int)(2f * _radius.Value / _tile.Value) + 1;
            _cells = _side * _side;
            if (_layers.Length != _cells)
            {
                _layers = new byte[_cells];
                _heights = new float[_cells * Layers];
                _nogo = new bool[_cells * Layers];
            }
            Array.Clear(_layers, 0, _layers.Length);
            _next = 0;
            _building = true;
        }

        // Sample a slice of squares: the navmesh height on each surface found looking down.
        private static void Step()
        {
            float tile = _tile.Value;
            float radius = _radius.Value;
            float top = _center.y + LookAbove;
            float depth = LookAbove + LookBelow;
            Clock.Restart();
            for (; _next < _cells && Clock.Elapsed.TotalMilliseconds < BudgetMs; _next++)
            {
                float x = _center.x - radius + (_next % _side) * tile;
                float z = _center.z - radius + (_next / _side) * tile;
                int count = Physics.RaycastNonAlloc(At(x, top, z), Vector3.down, Hits, depth, _mask);
                // RaycastNonAlloc returns hits in no order: sort top first, so the layer cap keeps the upper floors.
                for (int i = 0; i < count; i++)
                {
                    HitY[i] = Hits[i].point;
                }
                for (int i = 1; i < count; i++)
                {
                    var v = HitY[i];
                    int k = i - 1;
                    for (; k >= 0 && HitY[k].y < v.y; k--)
                    {
                        HitY[k + 1] = HitY[k];
                    }
                    HitY[k + 1] = v;
                }
                for (int i = 0; i < count && _layers[_next] < Layers; i++)
                {
                    var p = HitY[i];
                    if (!NavMesh.SamplePosition(p, out var nh, OnSurface, NavMesh.AllAreas))
                    {
                        continue;
                    }
                    var q = nh.position;
                    float dx = q.x - x, dz = q.z - z;
                    if (dx * dx + dz * dz > tile * tile || Math.Abs(q.y - p.y) > OnSurface || Layer(_next, q.y, Climb) >= 0)
                    {
                        continue;   // a neighbouring square's navmesh, another floor's, or this floor again
                    }
                    _heights[_next * Layers + _layers[_next]] = q.y;
                    _nogo[_next * Layers + _layers[_next]] = InNoGo(q);
                    _layers[_next]++;
                }
            }
            if (_next < _cells)
            {
                return;
            }
            _building = false;
            _builtAt = Time.time;
            Wire(tile, radius);
        }

        // The layer of square c within limit of height y (the closest), or -1.
        private static int Layer(int c, float y, float limit)
        {
            int best = -1;
            float bestDy = limit;
            for (int k = 0; k < _layers[c]; k++)
            {
                float dy = Math.Abs(_heights[c * Layers + k] - y);
                if (dy <= bestDy)
                {
                    best = k;
                    bestDy = dy;
                }
            }
            return best;
        }

        // Lines between neighbouring squares on one stretch of navmesh, and a bright line along every square side where
        // the navmesh stops.
        private static void Wire(float tile, float radius)
        {
            Verts.Clear();
            Colors.Clear();
            float half = tile * 0.5f;
            // Stairs climb more than Climb between squares 1 m apart, so neighbours may differ by the rise over the gap.
            float reach = StepUp + MaxRise * tile;
            float reachDiag = StepUp + MaxRise * tile * 1.414f;
            for (int c = 0; c < _cells; c++)
            {
                int i = c % _side, j = c / _side;
                float x = _center.x - radius + i * tile;
                float z = _center.z - radius + j * tile;
                for (int k = 0; k < _layers[c]; k++)
                {
                    float y = _heights[c * Layers + k];
                    float ly = y + Lift;
                    bool nogo = _nogo[c * Layers + k];
                    // to the right, forward and diagonal neighbours (each pair once); red when this square is no-go floor
                    Join(i + 1, j, x + tile, z, x, ly, z, y, reach, nogo ? NoGoColor : GridColor);
                    Join(i, j + 1, x, z + tile, x, ly, z, y, reach, nogo ? NoGoColor : GridColor);
                    Join(i + 1, j + 1, x + tile, z + tile, x, ly, z, y, reachDiag, nogo ? NoGoDiagColor : DiagColor);
                    // where the navmesh stops: the square's side, bright
                    if (!Has(i - 1, j, y, reach)) Edge(At(x - half, ly, z - half), At(x - half, ly, z + half));
                    if (!Has(i + 1, j, y, reach)) Edge(At(x + half, ly, z - half), At(x + half, ly, z + half));
                    if (!Has(i, j - 1, y, reach)) Edge(At(x - half, ly, z - half), At(x + half, ly, z - half));
                    if (!Has(i, j + 1, y, reach)) Edge(At(x - half, ly, z + half), At(x + half, ly, z + half));
                }
            }
            int n = Verts.Count;
            var idx = new int[n];
            for (int k = 0; k < n; k++)
            {
                idx[k] = k;
            }
            _mesh.Clear();
            _mesh.vertices = Verts.ToArray();
            _mesh.colors32 = Colors.ToArray();
            _mesh.SetIndices(idx, MeshTopology.Lines, 0);
            _mesh.RecalculateBounds();
        }

        // True where the game would kill whoever stands there (shared with PathingApi.IsNoGo).
        private static bool InNoGo(Vector3 p) => NoGoFloor.Contains(p);

        private static bool Has(int i, int j, float y, float limit)
        {
            if (i < 0 || j < 0 || i >= _side || j >= _side)
            {
                return true;   // outside the drawn square: not an edge of the navmesh
            }
            return Layer(j * _side + i, y, limit) >= 0;
        }

        private static void Join(int i, int j, float nx, float nz, float x, float ly, float z, float y, float limit, Color32 color)
        {
            if (i >= _side || j >= _side)
            {
                return;
            }
            int k = Layer(j * _side + i, y, limit);
            if (k < 0)
            {
                return;
            }
            Verts.Add(At(x, ly, z));
            Verts.Add(At(nx, _heights[(j * _side + i) * Layers + k] + Lift, nz));
            Colors.Add(color);
            Colors.Add(color);
        }

        private static void Edge(Vector3 a, Vector3 b)
        {
            Verts.Add(a);
            Verts.Add(b);
            Colors.Add(EdgeColor);
            Colors.Add(EdgeColor);
        }

        private static void DrawLinks(Vector3 here)
        {
            _linesUsed = 0;
            float range = _radius.Value + 20f;
            float rangeSq = range * range;

            var doors = BotDoorsController.CreateOrFind(false)?._navMeshDoorLinks;
            if (doors != null)
            {
                for (int i = 0; i < doors.Count; i++)
                {
                    var link = doors[i];
                    if (link == null || Flat(link.Close1 - here) > rangeSq)
                    {
                        continue;
                    }
                    var state = link.Door != null ? link.Door.DoorState : EDoorState.None;
                    var c = state == EDoorState.Locked ? Color.red : state == EDoorState.Open ? Color.green : Color.yellow;
                    Line(Up(link.Close1, 0.15f), Up(link.Open2, 0.15f), c, 0.06f);
                }
            }

            foreach (var e in Padlocks.Entries)
            {
                if (e.Target == null || Flat(e.Leaf.center - here) > rangeSq)
                {
                    continue;
                }
                var pad = e.LockPos;
                Line(pad, Up(pad, 2.5f), Padlocks.IsLive(e) ? Color.magenta : Color.grey, 0.05f);
                if (e.ThroughMode == 1 || e.ThroughMode == 2)
                {
                    Line(Up(e.ThroughA, 0.3f), Up(e.ThroughB, 0.3f), e.ThroughMode == 1 ? new Color(1f, 0.55f, 0f) : Color.green, 0.08f);
                }
            }

            // links and area blocks other mods asked for through PathingApi.AddLink / BlockArea
            ManagedLinks.Draw(here, rangeSq, Line);
            AreaBlocks.Draw(here, rangeSq, Line);

            // links other mods add through PathingApi.DebugLines
            PathingApi.RaiseDebugLines(here, rangeSq, Line);

            for (int i = _linesUsed; i < Lines.Count; i++)
            {
                if (Lines[i] != null && Lines[i].enabled)
                {
                    Lines[i].enabled = false;
                }
            }
        }

        private static void Line(Vector3 a, Vector3 b, Color c, float width)
        {
            LineRenderer lr;
            if (_linesUsed < Lines.Count)
            {
                lr = Lines[_linesUsed];
            }
            else
            {
                var go = new GameObject("link");
                go.transform.SetParent(_root.transform, false);
                lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = _material;
                lr.useWorldSpace = true;
                lr.positionCount = 2;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                Lines.Add(lr);
            }
            _linesUsed++;
            lr.enabled = true;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.startColor = c;
            lr.endColor = c;
            lr.SetPosition(0, a);
            lr.SetPosition(1, b);
        }

        private static void Destroy()
        {
            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root);
            }
            if (_mesh != null)
            {
                UnityEngine.Object.Destroy(_mesh);
            }
            if (_material != null)
            {
                UnityEngine.Object.Destroy(_material);
            }
            _root = null;
            _mesh = null;
            _material = null;
            _world = IntPtr.Zero;
            _building = false;
            Lines.Clear();
            Verts.Clear();
            Colors.Clear();
        }

        private static float Flat(Vector3 d) => d.x * d.x + d.z * d.z;

        private static Vector3 Up(Vector3 v, float dy)
        {
            v.y += dy;
            return v;
        }

        // (not Vector3's constructor: a call into the game's code each time, on SPT 5.0)
        private static Vector3 At(float x, float y, float z)
        {
            Vector3 v = default;
            v.x = x;
            v.y = y;
            v.z = z;
            return v;
        }
    }
}
