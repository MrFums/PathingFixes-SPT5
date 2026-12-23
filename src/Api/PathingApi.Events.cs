using System;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace PathingFixes
{
    // Events for other mods. Each is raised on the main thread, only when something subscribes costs anything, and a
    // handler that throws is dropped (one warning) so one mod's bug can't break the door logic or another mod.
    // Subscribing by name: Type.GetType("PathingFixes.PathingApi, PathingFixes").GetEvent("DoorLinksReady")
    // .AddEventHandler(null, (Action)MyHandler).
    public static partial class PathingApi
    {
        // Raised once a raid, right after BotsController.Init, when Pathing Fixes has built its door links (also when
        // it had to skip them). Stock and added links, carvers and padlock links-to-door are all in place by then.
        public static event Action DoorLinksReady;

        // True from DoorLinksReady until the next raid's BotsController.Init: a mod that loads late can check it
        // instead of waiting for the event.
        public static bool DoorLinksBuilt { get; private set; }

        // A padlock came off (door, crate or safe). opener: the bot that reached a padlocked door from the padlock
        // side; null when a player shot it, or something else unlocked it (a mod, a debug key).
        public static event Action<WorldInteractiveObject, Player> PadlockOpened;

        // Pathing Fixes cut a doorway out of the navmesh (true) or put it back (false). The object is a Door (lock
        // carving, padlock refusals), a Switch (power-switch gate) or an ExfiltrationDoor (exfil gate). Only changes
        // are raised; the state at raid start is what IsDoorwayBlocked says once DoorLinksReady has fired.
        public static event Action<MonoBehaviour, bool> DoorwayBlockChanged;

        internal static void RaiseDoorLinksReady()
        {
            DoorLinksBuilt = true;
            var handlers = DoorLinksReady;
            if (handlers == null)
            {
                return;
            }
            foreach (Action h in handlers.GetInvocationList())
            {
                try
                {
                    h();
                }
                catch (Exception ex)
                {
                    DoorLinksReady -= h;
                    Dropped(nameof(DoorLinksReady), h, ex);
                }
            }
        }

        internal static void RaisePadlockOpened(WorldInteractiveObject target, Player opener)
        {
            var handlers = PadlockOpened;
            if (handlers == null)
            {
                return;
            }
            foreach (Action<WorldInteractiveObject, Player> h in handlers.GetInvocationList())
            {
                try
                {
                    h(target, opener);
                }
                catch (Exception ex)
                {
                    PadlockOpened -= h;
                    Dropped(nameof(PadlockOpened), h, ex);
                }
            }
        }

        internal static void RaiseDoorwayBlockChanged(MonoBehaviour doorway, bool blocked)
        {
            var handlers = DoorwayBlockChanged;
            if (handlers == null || doorway == null)
            {
                return;
            }
            foreach (Action<MonoBehaviour, bool> h in handlers.GetInvocationList())
            {
                try
                {
                    h(doorway, blocked);
                }
                catch (Exception ex)
                {
                    DoorwayBlockChanged -= h;
                    Dropped(nameof(DoorwayBlockChanged), h, ex);
                }
            }
        }

        private static void Dropped(string evt, Delegate h, Exception ex)
        {
            string who = h.Method?.DeclaringType?.FullName ?? "a mod";
            PathingFixesPlugin.Log.LogWarning($"{evt}: a handler from {who} failed and was dropped: {ex.GetBaseException().Message}");
        }
    }
}
