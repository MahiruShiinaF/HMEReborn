using AdminToys;
using UnityEngine;

namespace ProjectMER.Features.Objects;

// Only the stock 10x10, +Y facing Plane. Never edit the prefab or the shared render mesh.
internal static class PlaneCollision
{
    private static Mesh? _mesh;

    internal static Mesh Simplify(Mesh source)
    {
        if (source == null || !source) return source!;
        if (source.bounds.center.sqrMagnitude > 1e-10f ||
            (source.bounds.size - new Vector3(10, 0, 10)).sqrMagnitude > 1e-10f ||
            source.subMeshCount != 1 || source.GetIndexCount(0) != 600) return source;
        if (_mesh) return _mesh!;
        _mesh = new Mesh
        {
            name = "PMER Plane collision",
            vertices = new Vector3[] { new(-5,0,-5), new(-5,0,5), new(5,0,5), new(5,0,-5) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }
        };
        return _mesh;
    }

    private static readonly Queue<(PrimitiveObjectToy Toy, float Due)> Queue = new();
    private static readonly HashSet<PrimitiveObjectToy> Pending = [];
    private static MEC.CoroutineHandle _worker;

    internal static void Apply(PrimitiveObjectToy toy)
    {
        if (toy.NetworkPrimitiveType != PrimitiveToyType.Plane ||
            (toy.NetworkPrimitiveFlags & PrimitiveFlags.Collidable) == 0 || !Pending.Add(toy)) return;
        Queue.Enqueue((toy, Time.time + .05f));
        if (Pending.Count == 1) _worker = MEC.Timing.RunCoroutine(Drain());
    }

    private static IEnumerator<float> Drain()
    {
        while (Queue.Count != 0)
        {
            yield return MEC.Timing.WaitForOneFrame;
            int budget = 64;
            while (budget-- > 0 && Queue.Count > 0 && Queue.Peek().Due <= Time.time)
            {
                var (toy, _) = Queue.Dequeue();
                Pending.Remove(toy);
                if (toy && (toy.NetworkPrimitiveFlags & PrimitiveFlags.Collidable) != 0)
                    ApplyInitialized(toy);
            }
        }
    }

    private static void ApplyInitialized(PrimitiveObjectToy toy)
    {
        if (toy.NetworkPrimitiveType != PrimitiveToyType.Plane ||
            toy._collider is not MeshCollider collider || !collider || !collider.sharedMesh) return;
        var simple = Simplify(collider.sharedMesh);
        if (simple != collider.sharedMesh) collider.sharedMesh = simple;
    }

    internal static void Release()
    {
        if (Queue.Count != 0) MEC.Timing.KillCoroutines(_worker);
        Queue.Clear();
        Pending.Clear();
        if (_mesh) UnityEngine.Object.Destroy(_mesh);
        _mesh = null;
    }
}
