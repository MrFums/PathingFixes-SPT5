using System;
using Comfort.Common;
using EFT;
using PathingFixes.Doors;
using PathingFixes.Floors;
using PathingFixes.Rooms;

namespace PathingFixes
{
    // Lets go of everything that belongs to a raid as soon as its world is gone. The lists below hold the map's doors,
    // gates and crates; kept until the next raid, they keep the last map's objects in memory (R_F found up to 387
    // doors still held, 2026-12-26).
    internal static class RaidEnd
    {
        private static IntPtr _world;

        internal static void Tick()
        {
            // Unity's null: a destroyed world counts as none
            GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            IntPtr now = world != null ? world.Pointer : IntPtr.Zero;
            if (now == _world)
            {
                return;
            }
            bool ended = _world != IntPtr.Zero;
            _world = now;
            if (!ended)
            {
                return;
            }
            Run(RoomFloors.Clear);
            Run(AddedFloors.Clear);
            Run(Padlocks.Clear);
            Run(DoorWatch.Clear);
            Run(Barriers.Clear);
            Run(NoGoFloor.Clear);
            Run(DoorGaps.Clear);
            PathingFixesPlugin.Log.LogInfo("Raid over: the map's doors, gates, padlocks and rooms let go");
        }

        private static void Run(Action clear)
        {
            try
            {
                clear();
            }
            catch (Exception ex)
            {
                PathingFixesPlugin.Log.LogWarning("Raid end cleanup: " + ex.Message);
            }
        }
    }
}
