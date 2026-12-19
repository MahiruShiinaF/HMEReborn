using AdminToys;
using Mirror;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Serializable.Schematics;
using SL15.Shared;
using UnityEngine;

namespace ProjectMER.Features.Objects;

// A single owner holds all the visual IDs. No Update, collider or separate
// transform synchronisation is needed for a line attached to the parent toy.
internal sealed class PrimitiveOutline : MonoBehaviour
{
    private ClientSidePrimitive[] _edges = [];
    private readonly List<PrimitiveObjectToy> _zoneEdges = [];
    private bool _visible;
    internal static int Total { get; private set; }
    internal static int Skipped { get; private set; }
    internal int Segments { get; private set; }

    internal void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        foreach (var edge in _edges)
        {
            if (visible) ClientSideToyManager.Register(edge);
            else ClientSideToyManager.Unregister(edge.NetId);
        }
        foreach (var toy in _zoneEdges)
            if (toy) toy.NetworkPrimitiveFlags = visible ? PrimitiveFlags.Visible : PrimitiveFlags.None;
    }

    internal static void Attach(SchematicBlockData block, Transform parent, uint parentId, PrimitiveFlags flags)
    {
        var p = block.Properties;
        if (parentId == 0 ||
            !p.TryGetValue("Outline", out var on) || !bool.TryParse(on?.ToString(), out var enabled) || !enabled)
            return;

        float width = PrimitiveEdges.DefaultWidth;
        if (p.TryGetValue("OutlineWidth", out var raw) && raw != null)
        {
            if (!float.TryParse(Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out width) || float.IsInfinity(width) || float.IsNaN(width) || width <= 0) return;
        }

        string hex = p.TryGetValue("OutlineColor", out var value) ? value?.ToString() ?? "" : PrimitiveEdges.DefaultColor;
        if ((hex.Length != 7 && hex.Length != 9) || hex[0] != '#' || !hex.Skip(1).All(Uri.IsHexDigit))
            hex = PrimitiveEdges.DefaultColor;
        var color = hex.GetColorFromString();
        if (color.a <= 0) return;
        var edges = PrimitiveEdges.Build(Convert.ToInt32(p["PrimitiveType"]), width);
        if (edges.Count == 0) return;
        int limit = ProjectMER.Singleton.Config?.OutlineEdgeLimit ?? 0;
        if (limit > 0 && Total + edges.Count > limit)
        {
            if (++Skipped == 1) Logger.Warn("Outline edge limit reached. See mp perf outline.");
            return;
        }
        var owner = parent.gameObject.AddComponent<PrimitiveOutline>();
        owner.Segments = edges.Count;
        Total += edges.Count;
        bool visible = (flags & PrimitiveFlags.Visible) != 0;
        if (parent.GetComponentInParent<CullingZoneObject>() != null)
        {
            // Keep zone visibility and observer management on the normal server path.
            foreach (var edge in edges)
            {
                var toy = Instantiate(PrefabManager.PrimitiveObject, parent, false);
                toy.transform.SetLocalPositionAndRotation(edge.Center, edge.Rotation);
                toy.transform.localScale = edge.Scale;
                toy.NetworkPrimitiveType = PrimitiveToyType.Cube;
                owner._zoneEdges.Add(toy);
                toy.NetworkPrimitiveFlags = visible ? PrimitiveFlags.Visible : PrimitiveFlags.None;
                toy.NetworkMaterialColor = color;
                toy.NetworkIsStatic = true;
                NetworkServer.Spawn(toy.gameObject);
            }
            owner._visible = visible;
            return;
        }

        owner._edges = new ClientSidePrimitive[edges.Count];
        for (int i = 0; i < edges.Count; i++)
        {
            var edge = edges[i];
            var id = NetworkIdentity.GetNextNetworkId();
            owner._edges[i] = new ClientSidePrimitive
            {
                NetId = id, ParentNetId = parentId, IsStatic = true, MovementSmoothing = 0,
                Type = PrimitiveToyType.Cube, Color = color, Flags = PrimitiveFlags.Visible,
                LocalPosition = edge.Center, LocalRotation = edge.Rotation, Scale = edge.Scale
            };
        }
        owner.SetVisible(visible);
    }

    private void OnDestroy()
    {
        Total -= Segments;
        if (_visible)
            foreach (var edge in _edges) ClientSideToyManager.Unregister(edge.NetId);
    }
}
