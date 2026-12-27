using AdminToys;
using Mirror;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Serializable.Schematics;
using ProjectMER.Performance;
using UnityEngine;
using System.Threading;

namespace ProjectMER.Features.Objects;

public partial class SchematicObject
{
    private Color VisualColor(SchematicBlockData block)
    {
        string text = block.Properties["Color"].ToString();
        if (_lastVisualColor != text)
        {
            _lastVisualBase = text.GetColorFromString();
            _lastVisualColor = text;
        }
        return block.PrimitiveColor(_lastVisualBase);
    }

    private static bool Streamable(Transform parent, Vector3 size, Color color) =>
        size.magnitude <= 1.8f && Vector3.Scale(parent.lossyScale, size).magnitude <= 1.8f &&
        color.maxColorComponent <= 1f;

    private static bool Mergeable(SchematicBlockData b, Color color) =>
        ProjectMER.Singleton.Config!.MergeVisualCubes && !b.Properties.ContainsKey("CompactVisual") &&
        color.maxColorComponent <= 1f && color.a == 1 && b.Rotation.Equals(Vector3.zero) &&
        b.Scale.x > 0 && b.Scale.y > 0 && b.Scale.z > 0 && float.IsFinite(b.Scale.sqrMagnitude) &&
        float.IsFinite(b.Position.sqrMagnitude);

    private static VisualPlan.Input Input(SchematicBlockData b, Color color, bool stream) =>
        new(b.ObjectId, b.ParentId, b.Position, b.Scale, color, stream ? b.Scale.magnitude <= .35f ? 72 : 144 : 0);

    private static async Awaitable<VisualPlan> CompileVisuals(List<VisualPlan.Input> inputs, CancellationToken token)
    {
        var rows = inputs.ToArray();
        long epoch = SchematicCache.Epoch;
        if (rows.Length < 64) return VisualPlan.Get(rows, epoch);
        var work = Task.Run(() => VisualPlan.Get(rows, epoch));
        while (!work.IsCompleted) await Awaitable.NextFrameAsync(token);
        token.ThrowIfCancellationRequested();
        return work.GetAwaiter().GetResult();
    }

    private void PublishPart(VisualPlan plan, VisualPlan.Part part, Transform? parent)
    {
        var row = plan.Source[part.Index];
        uint netId = NetworkIdentity.GetNextNetworkId();
        uint anchor = ObjectFromId[row.Parent] == transform ? _decorationParent :
            ObjectFromId[row.Parent].GetComponent<NetworkIdentity>().netId;
        var toy = new ClientSidePrimitive
        {
            NetId = netId, ParentNetId = anchor, Type = PrimitiveToyType.Cube, Color = row.Color,
            LocalPosition = part.Position, LocalRotation = Quaternion.identity, Scale = part.Size,
            IsStatic = true, Flags = PrimitiveFlags.Visible
        };
        (_decorations ??= []).Add(row.Id, netId);
        foreach (int i in part.Members) _decorations.Add(plan.Source[i].Id, netId);
        MergedVisuals += part.Members.Length;
        ClientSideToyManager.Register(toy, parent, row.Tier, part.Cell);
    }

    internal bool CanPatch => _livePlan != null && !_building && _decorations != null &&
        ProjectMER.Singleton.Config is { AutoOptimization: true, UseClientSideStaticToys: true, MergeVisualCubes: true };

    // Only root-level plain visual leaves qualify. A change to gameplay semantics,
    // a sidecar or a parent falls back to the standard spawn path.
    internal async Awaitable<bool> Patch(SchematicObjectDataList data, CancellationToken token)
    {
        if (!CanPatch || !ObjectFromId.ContainsKey(data.RootObjectId) || data.Path != DirectoryPath ||
            File.Exists(Path.Combine(DirectoryPath, $"{Name}-Rigidbodies.json"))) return false;
        var rows = new List<VisualPlan.Input>(data.Blocks.Count);
        var ids = new HashSet<int>();
        foreach (var b in data.Blocks)
        {
            if (b.BlockType != BlockType.Primitive || b.ParentId != data.RootObjectId ||
                b.ObjectId == data.RootObjectId || !ids.Add(b.ObjectId) || !string.IsNullOrEmpty(b.AnimatorName) ||
                b.Properties == null || !SafePhysicsFields(b.Properties) ||
                (b.Properties.TryGetValue("Static", out var stationary) && stationary is not true) ||
                (b.Properties.TryGetValue("Collidable", out var solid) && solid is not false) ||
                b.GetPrimitiveFlags() != PrimitiveFlags.Visible ||
                (PrimitiveToyType)Convert.ToInt32(b.Properties["PrimitiveType"]) != PrimitiveToyType.Cube) return false;
            var color = VisualColor(b);
            if (!Mergeable(b, color)) return false;
            rows.Add(Input(b, color, ProjectMER.Singleton.Config!.StreamDecorations && Streamable(transform, b.Scale, color)));
            if ((rows.Count & 127) == 0) await Awaitable.NextFrameAsync(token);
        }
        var plan = await CompileVisuals(rows, token);
        token.ThrowIfCancellationRequested();
        if (!this || !CanPatch || Events.Handlers.Schematic.HasLifetimeHooks) return false;
        var old = _livePlan!;
        var previous = new Dictionary<int, VisualPlan.Part>(old.Parts.Length);
        foreach (var piece in old.Parts) previous.Add(old.Source[piece.Index].Id, piece);
        var changed = new List<VisualPlan.Part>();
        var next = new Dictionary<int, uint>(rows.Count);
        foreach (var piece in plan.Parts)
        {
            var row = plan.Source[piece.Index];
            if (previous.TryGetValue(row.Id, out var before) && before.Position.Equals(piece.Position) &&
                before.Size.Equals(piece.Size) && old.Source[before.Index].Tier == row.Tier &&
                old.Source[before.Index].Color.Equals(row.Color) && _decorations!.TryGetValue(row.Id, out uint id) &&
                ClientSideToyManager.Exists(id))
            {
                previous.Remove(row.Id);
                next.Add(row.Id, id);
                foreach (var member in piece.Members) next.Add(plan.Source[member].Id, id);
            }
            else changed.Add(piece);
        }
        if (changed.Count + previous.Count > 256) return false;
        // Commit without yielding: a cancelled or invalid edit leaves the live model intact.
        foreach (int key in previous.Keys) ClientSideToyManager.Unregister(_decorations![key]);
        _decorations = next;
        foreach (var piece in changed) PublishPart(plan, piece, plan.Source[piece.Index].Tier > 0 ? transform : null);
        AutoVisuals = rows.Count;
        MergedVisuals = rows.Count - plan.Parts.Length;
        _expected = rows.Count + 1;
        _livePlan = plan;
        return true;
    }
}
