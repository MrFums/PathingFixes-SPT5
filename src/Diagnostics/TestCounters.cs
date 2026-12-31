using System;
using System.Reflection;

namespace PathingFixes
{
    // Counts for the dev-only RaidTest plugin (raid self-tests), found by name so nothing references it. Without
    // RaidTest installed every call does nothing.
    internal static class TestCounters
    {
        private static readonly MethodInfo Inc =
            Type.GetType("RaidTest.Counters, RaidTest")?.GetMethod("Inc", new[] { typeof(string), typeof(int) });

        internal static bool On => Inc != null;

        internal static void Add(string key, int by = 1)
        {
            if (Inc == null)
            {
                return;
            }
            try
            {
                Inc.Invoke(null, new object[] { key, by });
            }
            catch
            {
                // Counting must never break the raid.
            }
        }
    }
}
