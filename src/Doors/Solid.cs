using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PathingFixes.Doors
{
    // Measuring the solid parts of doors and gates: which ones stop a body, and a navmesh cut in the shape of one.
    internal static class Solid
    {
        // Anything smaller (a handle, a lever, a button box) doesn't stop anybody.
        private const float MinHeight = 1f, MinWidth = 0.8f;

        private static int _playerLayer = -2;

        internal static bool Stops(Collider part)
        {
            if (part == null || part.isTrigger || !part.enabled || !part.gameObject.activeInHierarchy)
            {
                return false;
            }
            Vector3 size = part.bounds.size;
            if (size.y < MinHeight || Mathf.Max(size.x, size.z) < MinWidth)
            {
                return false;
            }
            if (_playerLayer == -2)
            {
                _playerLayer = LayerMask.NameToLayer("Player");
            }
            return _playerLayer < 0 || !Physics.GetIgnoreLayerCollision(_playerLayer, part.gameObject.layer);
        }

        // Bots walk through the spot the part stands on, as far as the navmesh knows: there is floor under it, at one
        // of three spots along its long side.
        internal static bool HasFloorUnder(Collider part)
        {
            Shape(part, out Vector3 middle, out Quaternion turn, out Vector3 size);
            Vector3 along = turn * (size.x >= size.z ? Vector3.right : Vector3.forward);
            float half = Mathf.Max(size.x, size.z) * 0.5f, reach = part.bounds.extents.y + 0.6f;
            for (int i = -1; i <= 1; i++)
            {
                Vector3 at = middle + along * (half * 0.6f * i);
                if (NavMesh.SamplePosition(at, out NavMeshHit hit, reach, NavMesh.AllAreas))
                {
                    float dx = hit.position.x - at.x, dz = hit.position.z - at.z;
                    if (dx * dx + dz * dz < 0.04f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // An obstacle that cuts the part's shape out of the navmesh. It is made switched off.
        internal static NavMeshObstacle Cut(Collider part, string name, Transform home)
        {
            Shape(part, out Vector3 middle, out Quaternion turn, out Vector3 size);
            var go = new GameObject(name);
            go.transform.SetParent(home, false);
            go.transform.SetPositionAndRotation(middle, turn);
            NavMeshObstacle cut = go.AddComponent<NavMeshObstacle>();
            cut.shape = NavMeshObstacleShape.Box;
            cut.center = Vector3.zero;
            cut.size = size;
            cut.carving = false;
            return cut;
        }

        // The part as a turned box in the world. A mesh gives the box round its own mesh, so a door that stands at an
        // angle to the map isn't cut out as a big square.
        private static void Shape(Collider part, out Vector3 middle, out Quaternion turn, out Vector3 size)
        {
            Transform t = part.transform;
            Vector3 center;
            BoxCollider box = part.TryCast<BoxCollider>();
            Mesh mesh = box == null ? part.TryCast<MeshCollider>()?.sharedMesh : null;
            if (box != null)
            {
                center = box.center;
                size = box.size;
            }
            else if (mesh != null)
            {
                Bounds own = mesh.bounds;
                center = own.center;
                size = own.size;
            }
            else
            {
                Bounds b = part.bounds;
                middle = b.center;
                turn = Quaternion.identity;
                size = b.size;
                return;
            }
            Vector3 scale = t.lossyScale;
            middle = t.TransformPoint(center);
            turn = t.rotation;
            size = new Vector3(Mathf.Abs(size.x * scale.x), Mathf.Abs(size.y * scale.y), Mathf.Abs(size.z * scale.z));
        }
    }
}
