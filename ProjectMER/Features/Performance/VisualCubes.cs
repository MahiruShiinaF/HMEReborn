using ProjectMER.Features.ClientSideToys;
using UnityEngine;

namespace ProjectMER.Performance;

// Only automatic opaque decorative cubes enter this pass. An exact full-face
// match prevents shortcuts across holes, bevels, color boundaries or LOD cells.
internal sealed class VisualCubes
{
    internal sealed class Piece(int id, ClientSidePrimitive toy, Transform? parent, int tier)
    {
        internal readonly int Id = id;
        internal readonly ClientSidePrimitive Toy = toy;
        internal readonly Transform? Parent = parent;
        internal readonly int Tier = tier;
        internal readonly Vector3Int Cell = Vector3Int.FloorToInt(toy.LocalPosition / 16f);
        internal Piece? Next;
        internal Piece Tail = null!;
        internal bool Absorbed;
    }

    private readonly record struct Face(uint Parent, Color Color, Vector3Int Cell, int Tier, int Axis, Vector3 Point, Vector3 Span);
    private readonly Dictionary<Face, Piece> _starts = [], _ends = [];
    internal readonly List<Piece> Pieces = [];

    private static Face Edge(Piece p, int axis, int sign)
    {
        var toy = p.Toy;
        var size = toy.Scale;
        var point = toy.LocalPosition;
        point[axis] += sign * size[axis] * .5f;
        size[axis] = 0;
        return new Face(toy.ParentNetId, toy.Color, p.Cell, p.Tier, axis, point, size);
    }

    private void Index(Piece p, bool add)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            var start = Edge(p, axis, -1);
            var end = Edge(p, axis, 1);
            if (add)
            {
                _starts[start] = p;
                _ends[end] = p;
            }
            else
            {
                if (_starts.TryGetValue(start, out var a) && a == p) _starts.Remove(start);
                if (_ends.TryGetValue(end, out var b) && b == p) _ends.Remove(end);
            }
        }
    }

    internal void Add(int id, ClientSidePrimitive toy, Transform? parent, int tier)
    {
        var piece = new Piece(id, toy, parent, tier);
        piece.Tail = piece;
        Pieces.Add(piece);
        for (int axis = 0; axis < 3; axis++)
        {
            if (!_ends.TryGetValue(Edge(piece, axis, -1), out var other) &&
                !_starts.TryGetValue(Edge(piece, axis, 1), out other)) continue;
            float lo = Mathf.Min(Edge(piece, axis, -1).Point[axis], Edge(other, axis, -1).Point[axis]);
            float hi = Mathf.Max(Edge(piece, axis, 1).Point[axis], Edge(other, axis, 1).Point[axis]);
            var pos = toy.LocalPosition;
            var size = toy.Scale;
            pos[axis] = (lo + hi) * .5f;
            size[axis] = hi - lo;
            if (size[axis] <= 0 || pos[axis] - size[axis] * .5f != lo ||
                pos[axis] + size[axis] * .5f != hi) continue;
            Index(other, false);
            toy.LocalPosition = pos;
            toy.Scale = size;
            piece.Tail.Next = other;
            piece.Tail = other.Tail;
            other.Absorbed = true;
            axis = -1;
        }
        Index(piece, true);
    }
}
