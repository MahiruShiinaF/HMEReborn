using ProjectMER.Features.ClientSideToys;
using UnityEngine;

namespace ProjectMER.Performance;

// Snapshots contain value types only. Never share transforms, client network IDs
// or mutable event data between two instances of the same model.
internal sealed class VisualPlan
{
    internal readonly record struct Input(int Id, int Parent, Vector3 Position, Vector3 Size, Color Color, int Tier);
    internal readonly record struct Part(int Index, Vector3 Position, Vector3 Size, Vector3Int Cell, int[] Members);

    private static readonly Dictionary<int, VisualPlan> Plans = [];
    private static readonly Queue<int> Order = new();
    private static int _count;
    private static long _lastUse;
    internal static void Trim(long now)
    {
        lock (Plans)
            if (now - _lastUse > TimeSpan.TicksPerMinute * 10) Clear();
    }
    internal static int Reused { get; private set; }
    internal readonly Input[] Source;
    internal readonly Part[] Parts;

    private VisualPlan(Input[] source)
    {
        Source = source;
        var cubes = new VisualCubes();
        for (int i = 0; i < source.Length; i++)
        {
            var row = source[i];
            cubes.Add(i, new ClientSidePrimitive { ParentNetId = unchecked((uint)row.Parent),
                Color = row.Color, LocalPosition = row.Position, Scale = row.Size }, null, row.Tier);
        }
        var parts = new List<Part>();
        var members = new List<int>();
        foreach (var piece in cubes.Pieces)
        {
            if (piece.Absorbed) continue;
            members.Clear();
            for (var child = piece.Next; child != null; child = child.Next) members.Add(child.Id);
            var toy = piece.Toy;
            parts.Add(new(piece.Id, toy.LocalPosition, toy.Scale,
                Vector3Int.FloorToInt(toy.LocalPosition / 16f), members.ToArray()));
        }
        Parts = parts.ToArray();
    }

    internal static VisualPlan Get(Input[] source, long epoch)
    {
        int key = 17;
        foreach (var row in source) key = unchecked(key * 31 + row.GetHashCode());
        lock (Plans)
        {
            _lastUse = DateTime.UtcNow.Ticks;
            // A hash is only a lookup hint; compare all geometry, colors, tiers and IDs.
            if (Plans.TryGetValue(key, out var plan) && plan.Source.SequenceEqual(source))
            {
                Reused++;
                return plan;
            }
        }
        // Compile outside the lock: small main-thread spawns must not wait for a large plan.
        var computed = new VisualPlan(source);
        lock (Plans)
        {
            if (source.Length > 65536 || epoch != SchematicCache.Epoch || Plans.ContainsKey(key)) return computed;
            while (Order.Count >= 64 || _count + source.Length > 65536)
            {
                var oldest = Order.Dequeue();
                _count -= Plans[oldest].Source.Length;
                Plans.Remove(oldest);
            }
            Plans.Add(key, computed);
            Order.Enqueue(key);
            _count += source.Length;
            return computed;
        }
    }

    internal static void Clear()
    {
        lock (Plans) { Plans.Clear(); Order.Clear(); _count = 0; }
    }
}
