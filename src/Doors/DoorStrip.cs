using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes.Doors
{
    // A strip of floor straight through a doorway, joined to the map's navmesh by a short link at each end. For doorways
    // where the game's floor stops to one side of the door: a single link would run at an angle and send bots into the
    // frame (Customs, 3 story dorms, outside stairs to the 2nd floor: floor half a metre right of the door on the landing).
    internal sealed class DoorStrip
    {
        // Doors that need one. Add a door only after a bot has walked it in and out on a test raid.
        private static readonly HashSet<string> Wanted = new HashSet<string>
        {
            "door_custom_Obshezhitie_00010",
        };

        internal static bool For(string door) => Wanted.Contains(door);

        // Metres from the leaf's middle to each end of the strip at most, its width, how far off the map's floor may be, and how
        // far onto that floor the links reach.
        private const float Front = 0.45f, Back = 0.7f, Width = 0.3f, Near = 0.7f, Onto = 0.15f, Gap = 0.1f, Least = 0.25f;
        private const float Edge = 0.05f, Thick = 0.1f;

        private NavMeshData _data;
        private NavMeshDataInstance _mesh;
        private NavMeshLinkInstance _in, _out;
        private Vector3 _front, _back;

        // The map's floor at both ends, where the links start and finish.
        internal Vector3 Outside, Inside;

        // door: the leaf's middle at floor height. way: out of the doorway, to the side the bots come from.
        internal static DoorStrip Make(Vector3 door, Vector3 way, out string why)
        {
            var strip = new DoorStrip { _front = Clear(door, way, Front), _back = Clear(door, -way, Back) };
            // the map's floor first: once the strip is in, it's the nearest floor itself
            if (!Floor(strip._front, way, out strip.Outside) || !Floor(strip._back, -way, out strip.Inside))
            {
                why = "no navmesh at one end of the doorway";
                return null;
            }
            strip._front.y = strip.Outside.y;
            strip._back.y = strip.Inside.y;
            why = strip.Build();
            if (why != null)
            {
                strip.Remove();
                return null;
            }
            return strip;
        }

        // The strip must stop before the map's floor: a link that ends where the two overlap joins the wrong one.
        private static Vector3 Clear(Vector3 door, Vector3 to, float far)
        {
            while (far > Least && NavMesh.SamplePosition(door + to * far, out NavMeshHit hit, 0.5f, NavMesh.AllAreas)
                   && new Vector2(hit.position.x - door.x - to.x * far, hit.position.z - door.z - to.z * far).sqrMagnitude < Gap * Gap)
            {
                far -= 0.05f;
            }
            return door + to * far;
        }

        private static bool Floor(Vector3 end, Vector3 away, out Vector3 at)
        {
            at = default;
            if (!NavMesh.SamplePosition(end + away * Onto, out NavMeshHit hit, Near, NavMesh.AllAreas))
            {
                return false;
            }
            at = hit.position;
            Vector3 on = at - end;
            on.y = 0f;
            if (on.sqrMagnitude > 0.0001f && NavMesh.SamplePosition(at + on.normalized * Onto, out NavMeshHit further, 0.1f, NavMesh.AllAreas))
            {
                at = further.position;
            }
            return Mathf.Abs(at.y - end.y) < 1f;
        }

        private string Build()
        {
            NavMeshData map = PathingApi.LargestMesh();
            if (map == null)
            {
                return "no navmesh on this map";
            }
            NavMeshBuildSettings settings = map.buildSettings;
            settings.agentTypeID = PathingApi.NavAgentType;
            settings.agentRadius = Edge;
            settings.minRegionArea = 0f;
            settings.overrideVoxelSize = true;
            settings.voxelSize = 0.025f;
            settings.overrideTileSize = true;
            settings.tileSize = 128;

            Vector3 middle = (_front + _back) / 2f, along = _front - _back;
            var sources = new Il2CppSystem.Collections.Generic.List<NavMeshBuildSource>();
            sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                size = new Vector3(Width + 2f * Edge, Thick, along.magnitude + 2f * Edge),
                transform = Matrix4x4.TRS(middle - Vector3.up * (Thick / 2f), Quaternion.LookRotation(along), Vector3.one),
                area = 0,
            });
            _data = new NavMeshData(settings.agentTypeID);
            // nothing in the scene holds it: keep a RAM clean from destroying it
            _data.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            if (!NavMeshBuilder.UpdateNavMeshData(_data, settings, sources, new Bounds(middle, new Vector3(4f, 3f, 4f))))
            {
                return "the floor strip could not be built";
            }
            _mesh = NavMesh.AddNavMeshData(_data);
            return _mesh.valid ? null : "the navmesh refused the floor strip";
        }

        // Joins both ends to the map, one way (from the front) or both. False when the navmesh refuses a link.
        internal bool Join(bool bothWays)
        {
            Unjoin();
            _in = Link(Outside, _front, bothWays);
            _out = Link(_back, Inside, bothWays);
            return _in.valid && _out.valid;
        }

        private static NavMeshLinkInstance Link(Vector3 from, Vector3 to, bool bothWays) => NavMesh.AddLink(new NavMeshLinkData
        {
            startPosition = from,
            endPosition = to,
            width = 0f,
            costModifier = -1f,
            bidirectional = bothWays,
            area = 0,
            agentTypeID = PathingApi.NavAgentType,
        });

        // Which part of the way through fails, for the log.
        internal string Why()
        {
            Vector3 middle = (_front + _back) / 2f;
            string On(Vector3 p) => NavMesh.SamplePosition(p, out NavMeshHit h, 0.3f, NavMesh.AllAreas) ? $"{h.position.x:0.00},{h.position.y:0.00},{h.position.z:0.00}" : "none";
            string Way(Vector3 a, Vector3 b)
            {
                var path = new NavMeshPath();
                NavMesh.CalculatePath(a, b, NavMesh.AllAreas, path);
                var c = path.corners;
                return path.status + (path.status == NavMeshPathStatus.PathComplete || c.Length == 0 ? "" : $" as far as {c[c.Length - 1].ToString("0.00")}");
            }
            return $"floor at the front {On(_front)}, middle {On(middle)}, back {On(_back)}; onto it {Way(Outside, _front)}, along it {Way(_front, _back)}, off it {Way(_back, Inside)}; map floor {Outside} and {Inside}; built {_data?.sourceBounds.ToString()}";
        }

        private void Unjoin()
        {
            if (_in.valid)
            {
                NavMesh.RemoveLink(_in);
            }
            if (_out.valid)
            {
                NavMesh.RemoveLink(_out);
            }
            _in = _out = default;
        }

        internal void Remove()
        {
            Unjoin();
            if (_mesh.valid)
            {
                NavMesh.RemoveNavMeshData(_mesh);
            }
            _mesh = default;
            if (_data != null)
            {
                Object.Destroy(_data);
            }
            _data = null;
        }
    }
}
