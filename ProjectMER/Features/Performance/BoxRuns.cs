using UnityEngine;

namespace ProjectMER.Performance;

// Keep individual visual and client collision messages. Only join server-side
// unit boxes whose full faces coincide exactly in the same local frame.
internal sealed class BoxRuns
{
    private readonly record struct Face(Transform Parent, int Axis, Vector3 Point, Vector3 Span);
    private readonly Dictionary<Face, BoxCollider> _starts = [], _ends = [];

    private static Face Edge(BoxCollider box, int axis, int sign)
    {
        var t = box.transform;
        Vector3 size = Vector3.Scale(t.localScale, box.size);
        var center = t.localPosition + Vector3.Scale(t.localScale, box.center);
        center[axis] += sign * size[axis] * .5f;
        size[axis] = 0;
        return new Face(t.parent, axis, center, size);
    }

    private void Track(BoxCollider box, bool add)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            var start = Edge(box, axis, -1);
            var end = Edge(box, axis, 1);
            if (add)
            {
                _starts[start] = box;
                _ends[end] = box;
            }
            else
            {
                if (_starts.TryGetValue(start, out var a) && a == box) _starts.Remove(start);
                if (_ends.TryGetValue(end, out var b) && b == box) _ends.Remove(end);
            }
        }
    }

    internal int Add(BoxCollider box)
    {
        var t = box.transform;
        var scale = t.localScale;
        if (box.isTrigger || box.sharedMaterial || !box.enabled || !t.parent ||
            !t.localRotation.Equals(Quaternion.identity) || scale.x <= 0 || scale.y <= 0 || scale.z <= 0 ||
            !float.IsFinite(scale.sqrMagnitude) || !float.IsFinite(t.localPosition.sqrMagnitude)) return 0;
        int count = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            if (!_ends.TryGetValue(Edge(box, axis, -1), out var other) &&
                !_starts.TryGetValue(Edge(box, axis, 1), out other)) continue;
            if (!other || !other.enabled || other.transform.parent != t.parent || other.gameObject.layer != box.gameObject.layer) continue;
            float lo = Mathf.Min(Edge(box, axis, -1).Point[axis], Edge(other, axis, -1).Point[axis]);
            float hi = Mathf.Max(Edge(box, axis, 1).Point[axis], Edge(other, axis, 1).Point[axis]);
            float c = ((lo + hi) * .5f - t.localPosition[axis]) / scale[axis];
            float length = (hi - lo) / scale[axis];
            float world = t.localPosition[axis] + c * scale[axis], half = length * scale[axis] * .5f;
            if (world - half != lo || world + half != hi || !(length > 0)) continue;
            Track(other, false);
            other.enabled = false;
            var center = box.center;
            var size = box.size;
            center[axis] = c;
            size[axis] = length;
            box.center = center;
            box.size = size;
            count++;
            axis = -1; // A new run can itself meet another full face.
        }
        Track(box, true);
        return count;
    }
}
