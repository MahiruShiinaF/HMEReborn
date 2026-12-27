using UnityEngine;
using LabApi.Features.Wrappers;

namespace ProjectMER.Features.ClientSideToys;

// Only trust a solid HMER cube that was actually published as opaque. Unknown
// map colliders (glass, triggers, doors, invisible blockers) never hide a cell.
internal static class OpaqueWalls
{
    private static readonly Dictionary<uint, BoxCollider> ById = [];
    private static readonly Dictionary<Collider, uint> Walls = [];
    private static int _frame, _checks, _revision;
    internal static bool HasWalls => Walls.Count != 0;
    internal static int Hits { get; private set; }

    internal readonly record struct Sample(Vector3 Eye, Bounds Target, uint Wall, Matrix4x4 Pose, float Until, int Revision);

    // Broad-phase in local cells. The actual collider stays live for bullets,
    // thrown items and teleportation even when no player is in its cell.
    private sealed class Partition(Transform parent)
    {
        internal readonly Dictionary<Vector3Int, Bounds> Cells = [];
        internal readonly Transform Parent = parent;
        internal int Count;
    }

    private static readonly Dictionary<Transform, Partition> Parts = [];
    private static readonly Dictionary<uint, Partition> Owners = [];

    private static bool MayBlock(Vector3 eye, Vector3 target)
    {
        // For a dense scene Unity's native broad phase is cheaper than a long scan.
        if (Parts.Count > 8) return true;
        int budget = 32;
        foreach (var part in Parts.Values)
        {
            if (!part.Parent) continue;
            budget -= part.Cells.Count;
            if (budget < 0) return true;
            var inv = part.Parent.worldToLocalMatrix;
            var a = inv.MultiplyPoint3x4(eye);
            var d = inv.MultiplyPoint3x4(target) - a;
            var ray = new Ray(a, d);
            foreach (var bounds in part.Cells.Values)
                if (bounds.IntersectRay(ray, out float distance) && distance * distance <= d.sqrMagnitude) return true;
        }
        return false;
    }

    internal static void Track(ClientSidePrimitive toy, BoxCollider box)
    {
        if (box.isTrigger || !box.enabled || !float.IsFinite(toy.Scale.sqrMagnitude)) return;
        var size = Vector3.Scale(toy.Scale, box.transform.parent.lossyScale);
        if (Mathf.Min(size.x, size.y, size.z) <= 0 ||
            (size.x >= 2 ? 1 : 0) + (size.y >= 2 ? 1 : 0) + (size.z >= 2 ? 1 : 0) < 2) return;
        ById[toy.NetId] = box;
        Walls.Add(box, toy.NetId);
        var parent = box.transform.parent;
        if (!Parts.TryGetValue(parent, out var part)) Parts.Add(parent, part = new(parent));
        Owners.Add(toy.NetId, part);
        part.Count++;
        var cell = Vector3Int.FloorToInt(toy.LocalPosition / 32f);
        var extent = new Bounds(toy.LocalPosition, Vector3.one * toy.Scale.magnitude);
        if (part.Cells.TryGetValue(cell, out var current)) extent.Encapsulate(current);
        part.Cells[cell] = extent;
        _revision++;
    }

    internal static void Remove(uint id)
    {
        if (ById.Remove(id, out var box)) { Walls.Remove(box); _revision++; }
        if (Owners.Remove(id, out var part) && --part.Count == 0) Parts.Remove(part.Parent);
    }

    internal static void Clear() { ById.Clear(); Walls.Clear(); Parts.Clear(); Owners.Clear(); _revision++; }

    internal static bool Covered(Player player, Vector3 eye, Bounds target, Dictionary<Player, Sample> cache)
    {
        if (Walls.Count == 0 || target.SqrDistance(eye) < 24 * 24) return false;
        float now = Time.unscaledTime;
        if (cache.TryGetValue(player, out var old) && old.Revision == _revision && now < old.Until &&
            old.Eye.Equals(eye) && old.Target.Equals(target) &&
            (old.Wall == 0 || (ById.TryGetValue(old.Wall, out var wall) && wall && wall.enabled &&
             wall.gameObject.activeInHierarchy && wall.transform.worldToLocalMatrix.Equals(old.Pose) &&
             ClientSideToyManager.Sent(player, old.Wall))))
        {
            Hits++;
            return old.Wall != 0;
        }
        cache[player] = new(eye, target, 0, default, now + .6f, _revision);
        if (_frame != Time.frameCount) { _frame = Time.frameCount; _checks = 0; }
        if (_checks++ >= 128 || !MayBlock(eye, target.center) || !Physics.Linecast(eye, target.center, out var hit,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) || !Walls.TryGetValue(hit.collider, out var id) ||
            !ClientSideToyManager.Sent(player, id)) return false;

        // Project every corner onto the SAME interior plane. A convex projection
        // entirely inside the original unit face cannot bridge a doorway, even
        // when the physical BoxCollider has been expanded by collision merging.
        var inv = hit.collider.transform.worldToLocalMatrix;
        var from = inv.MultiplyPoint3x4(eye);
        int axis = 0;
        for (int a = 1; a < 3; a++)
            if (Mathf.Abs(from[a]) > Mathf.Abs(from[axis])) axis = a;
        if (!float.IsFinite(from.sqrMagnitude) || Mathf.Abs(from[axis]) <= .5f) return false;
        var e = target.extents + Vector3.one * .25f;
        for (int i = 0; i < 8; i++)
        {
            var corner = target.center + new Vector3((i & 1) == 0 ? e.x : -e.x,
                (i & 2) == 0 ? e.y : -e.y, (i & 4) == 0 ? e.z : -e.z);
            var delta = inv.MultiplyPoint3x4(corner) - from;
            float t = -from[axis] / delta[axis];
            if (!(t > 0 && t < 1)) return false;
            var point = from + delta * t;
            if (!float.IsFinite(point.sqrMagnitude) || Mathf.Abs(point[(axis + 1) % 3]) >= .45f ||
                Mathf.Abs(point[(axis + 2) % 3]) >= .45f) return false;
        }
        cache[player] = new(eye, target, id, inv, now + 1f, _revision);
        return true;
    }
}
