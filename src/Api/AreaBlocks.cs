using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // Boxes other mods cut out of the navmesh for a while (PathingApi.BlockArea), with the carving NavMeshObstacle
    // Pathing Fixes uses for gates. Nothing exists here until a mod calls BlockArea; all go when the raid ends.
    internal static class AreaBlocks
    {
        private const float MaxSide = 100f;

        internal sealed class Block
        {
            internal int Id;
            internal string Owner;
            internal GameObject Go;
            internal Vector3 Center, Size;
            internal float Yaw;
            internal float Until;    // 0: until removed or the raid ends
        }

        private static readonly Dictionary<int, Block> Blocks = new Dictionary<int, Block>();
        private static readonly List<int> Expired = new List<int>();
        private static int _nextId = 1;
        private static IntPtr _world;

        internal static IEnumerable<Block> All => Blocks.Values;

        internal static int Add(Vector3 center, Vector3 size, float yaw, float seconds, string owner)
        {
            IntPtr world = World();
            if (world == IntPtr.Zero)
            {
                PathingFixesPlugin.Log.LogWarning($"BlockArea from {owner ?? "a mod"} refused: no raid");
                return 0;
            }
            if (_world != world)
            {
                Clear();
                _world = world;
            }
            if (!(size.x > 0.05f && size.y > 0.05f && size.z > 0.05f) || size.x > MaxSide || size.y > MaxSide || size.z > MaxSide)
            {
                PathingFixesPlugin.Log.LogWarning($"BlockArea from {owner ?? "a mod"} refused: size {size} (each side 0.05 to {MaxSide} m)");
                return 0;
            }
            var block = new Block
            {
                Id = _nextId++,
                Owner = owner ?? "a mod",
                Center = center,
                Size = size,
                Yaw = yaw,
                Until = seconds > 0f ? Time.time + seconds : 0f,
            };
            block.Go = new GameObject($"PathingFixes block {block.Id} ({block.Owner})");
            block.Go.transform.position = center;
            block.Go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            NavMeshObstacle obstacle = block.Go.AddComponent<NavMeshObstacle>();
            obstacle.size = size;
            obstacle.carving = true;
            Blocks[block.Id] = block;
            return block.Id;
        }

        internal static bool Remove(int id)
        {
            if (!Blocks.TryGetValue(id, out var block))
            {
                return false;
            }
            Destroy(block);
            Blocks.Remove(id);
            return true;
        }

        internal static bool IsActive(int id) => Blocks.ContainsKey(id);

        // Expires timed blocks, and removes them all when the raid ends.
        internal static void Tick()
        {
            if (Blocks.Count == 0)
            {
                return;
            }
            if (World() != _world)
            {
                Clear();
                return;
            }
            float now = Time.time;
            Expired.Clear();
            foreach (var block in Blocks.Values)
            {
                if (block.Until > 0f && now >= block.Until)
                {
                    Expired.Add(block.Id);
                }
            }
            foreach (int id in Expired)
            {
                Remove(id);
            }
        }

        private static void Destroy(Block block)
        {
            try
            {
                if (block.Go != null)
                {
                    UnityEngine.Object.Destroy(block.Go);
                }
            }
            catch
            {
            }
            block.Go = null;
        }

        private static void Clear()
        {
            foreach (var block in Blocks.Values)
            {
                Destroy(block);
            }
            Blocks.Clear();
        }

        private static IntPtr World()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            return world != null ? world.Pointer : IntPtr.Zero;
        }

        // Debug view: each block's footprint, orange, at its centre height.
        internal static void Draw(Vector3 here, float rangeSq, PathingApi.LineSink draw)
        {
            var orange = new Color(1f, 0.45f, 0.1f);
            foreach (var block in Blocks.Values)
            {
                float dx = block.Center.x - here.x, dz = block.Center.z - here.z;
                if (dx * dx + dz * dz > rangeSq)
                {
                    continue;
                }
                double r = block.Yaw * Math.PI / 180.0;
                float cos = (float)Math.Cos(r), sin = (float)Math.Sin(r);
                float hx = block.Size.x / 2f, hz = block.Size.z / 2f;
                var corners = new Vector3[4];
                for (int c = 0; c < 4; c++)
                {
                    float x = (c == 0 || c == 3) ? -hx : hx;
                    float z = c < 2 ? -hz : hz;
                    Vector3 p = default;
                    // Unity's yaw turns +z towards +x
                    p.x = block.Center.x + x * cos + z * sin;
                    p.y = block.Center.y + 0.2f;
                    p.z = block.Center.z - x * sin + z * cos;
                    corners[c] = p;
                }
                for (int c = 0; c < 4; c++)
                {
                    draw(corners[c], corners[(c + 1) % 4], orange, 0.06f);
                }
            }
        }
    }

    public static partial class PathingApi
    {
        // Cuts a box out of the navmesh, so bots route round it: centre, size (metres, each side 0.05 to 100), turned
        // yawDegrees about the vertical, for seconds (0 or less: until UnblockArea or the raid ends). owner: your mod's
        // name, for the log. Returns a handle (> 0), or 0 when refused. The cut reaches the navmesh a frame or so later.
        // Main thread only.
        public static int BlockArea(Vector3 center, Vector3 size, float yawDegrees, float seconds, string owner)
        {
            try
            {
                return AreaBlocks.Add(center, size, yawDegrees, seconds, owner);
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogWarning($"BlockArea from {owner ?? "a mod"} failed: {ex.Message}");
                return 0;
            }
        }

        // Puts the area back. False if the handle is unknown (expired, removed, or a past raid's).
        public static bool UnblockArea(int handle)
        {
            try
            {
                return AreaBlocks.Remove(handle);
            }
            catch
            {
                return false;
            }
        }

        // True while the block is in place.
        public static bool IsAreaBlocked(int handle) => AreaBlocks.IsActive(handle);
    }
}
