using System;
using EFT.Interactive;
using PathingFixes.Doors;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes
{
    // Door queries: read-only, they change nothing.
    public static partial class PathingApi
    {
        // The door links Pathing Fixes makes are named with this prefix; the map's own links aren't.
        public const string AddedDoorLinkPrefix = Doorways.LinkName;

        // The navmesh door link of a door, stock or added; null if it has none (or no raid). Walks the doors
        // controller's list (a few hundred links): cache the result rather than calling it every frame.
        public static NavMeshDoorLink GetDoorLink(WorldInteractiveObject door)
        {
            if (door == null)
            {
                return null;
            }
            try
            {
                var links = BotDoorsController.CreateOrFind(false)?._navMeshDoorLinks;
                if (links == null)
                {
                    return null;
                }
                IntPtr want = door.Pointer;
                for (int i = 0; i < links.Count; i++)
                {
                    var link = links[i];
                    if (link != null && link.Door != null && link.Door.Pointer == want)
                    {
                        return link;
                    }
                }
            }
            catch
            {
                // between raids the controller can be half torn down
            }
            return null;
        }

        // True for a link added at runtime (see AddedDoorLinkPrefix), false for the map's own.
        public static bool IsAddedDoorLink(NavMeshDoorLink link)
        {
            if (link == null)
            {
                return false;
            }
            string name = link.name;
            return name != null && name.StartsWith(AddedDoorLinkPrefix, StringComparison.Ordinal);
        }

        // Whether the doorway is cut out of the navmesh right now, so no bot route goes through it:
        //  - a Door: its link's closed carver is carving (locked, or a padlock refusal);
        //  - a Switch or ExfiltrationDoor gate: Pathing Fixes' blockers on it are carving (not open yet).
        // False for anything else, or a door with no link. A shut but unlocked door is not blocked: bots open it.
        // A padlocked door is not blocked either (only from the padlock side; see PadlockApi.CanOpenFrom).
        public static bool IsDoorwayBlocked(MonoBehaviour doorway)
        {
            if (doorway == null)
            {
                return false;
            }
            try
            {
                if (Gates.TryGetBlocked(doorway, out bool gate))
                {
                    return gate;
                }
                var wio = doorway.TryCast<WorldInteractiveObject>();
                if (wio == null)
                {
                    return false;
                }
                NavMeshObstacle carver = GetDoorLink(wio)?.Carver_Closed;
                return carver != null && carver.enabled && carver.carving;
            }
            catch
            {
                return false;
            }
        }
    }
}
