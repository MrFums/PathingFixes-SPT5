using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace PathingFixes
{
    // The raid's minefields and sniper zones (the floor the game kills whoever walks onto), with the ground box each
    // covers, so most points skip the game's own check. Found the first time something asks in a raid (the debug view,
    // or a mod through PathingApi), never otherwise. Was the debug view's own list until API 2.
    internal static class NoGoFloor
    {
        internal struct Zone
        {
            public BorderZone Area;
            public float MinX, MaxX, MinZ, MaxZ;
        }

        private static readonly List<Zone> Zones = new List<Zone>();
        private static IntPtr _world;

        // The zones for the current raid; empty with no raid.
        internal static List<Zone> Current
        {
            get
            {
                var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                if (world == null)
                {
                    Zones.Clear();
                    _world = IntPtr.Zero;
                    return Zones;
                }
                if (_world != world.Pointer)
                {
                    _world = world.Pointer;
                    Find();
                }
                return Zones;
            }
        }

        internal static void Clear()
        {
            Zones.Clear();
            _world = IntPtr.Zero;
        }

        private static void Find()
        {
            Zones.Clear();
            try
            {
                foreach (BorderZone zone in UnityEngine.Object.FindObjectsOfType<BorderZone>())
                {
                    if (zone == null || (zone.TryCast<Minefield>() == null && zone.TryCast<SniperFiringZone>() == null))
                    {
                        continue;
                    }
                    var half = zone._extents;
                    if (half.x <= 0f || half.z <= 0f)
                    {
                        if (zone.Collider == null)
                        {
                            continue;
                        }
                        half = zone.Collider.size / 2f;
                    }
                    var at = zone.transform;
                    var box = new Zone { Area = zone, MinX = float.MaxValue, MaxX = float.MinValue, MinZ = float.MaxValue, MaxZ = float.MinValue };
                    for (int c = 0; c < 4; c++)
                    {
                        var w = at.TransformPoint(new Vector3((c & 1) == 0 ? -half.x : half.x, 0f, (c & 2) == 0 ? -half.z : half.z));
                        box.MinX = Math.Min(box.MinX, w.x);
                        box.MaxX = Math.Max(box.MaxX, w.x);
                        box.MinZ = Math.Min(box.MinZ, w.z);
                        box.MaxZ = Math.Max(box.MaxZ, w.z);
                    }
                    Zones.Add(box);
                }
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogWarning($"No-go zones: listing failed, none known this raid: {ex.Message}");
            }
        }

        // True where the game would kill whoever stands there: inside a switched-on zone's deadly part.
        internal static bool Contains(Vector3 p)
        {
            foreach (var box in Current)
            {
                if (p.x < box.MinX || p.x > box.MaxX || p.z < box.MinZ || p.z > box.MaxZ || box.Area == null || !box.Area.enabled)
                {
                    continue;
                }
                try
                {
                    if (box.Area.IsInTriggerZone(p))
                    {
                        return true;
                    }
                }
                catch
                {
                    // a zone the game has torn down mid-raid: not no-go
                }
            }
            return false;
        }
    }

    public static partial class PathingApi
    {
        // Whether a point is on no-go floor: inside a switched-on minefield or sniper zone, by the game's own check.
        // Read-only. The zones are listed the first time anything asks in a raid.
        public static bool IsNoGo(Vector3 position)
        {
            try
            {
                return NoGoFloor.Contains(position);
            }
            catch
            {
                return false;
            }
        }

        // This raid's minefields and sniper zones (switched on or not; check zone.enabled). Empty with no raid.
        public static BorderZone[] NoGoZones()
        {
            var zones = NoGoFloor.Current;
            var all = new BorderZone[zones.Count];
            for (int i = 0; i < zones.Count; i++)
            {
                all[i] = zones[i].Area;
            }
            return all;
        }
    }
}
