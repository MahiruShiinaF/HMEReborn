using Mirror;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Elevators;
using ProjectMER.Features.Objects;
using UnityEngine;

namespace ProjectMER.HSM;

// Incremental snapshot. Do not traverse the entire scene or allocate component arrays.
internal sealed class ToolGunScan : IDisposable
{
    internal readonly MapEditorObject Target;
    internal readonly SchematicObject? Model;
    internal readonly HashSet<uint> Ids = new(), LiftIds = new();
    internal readonly List<NativeLiftRuntime> Lifts = new();
    internal int Bodies, Dynamic, Colliders, Lights, Shadows, Spots, Points, Running, Paused,
        Blocks, Auto, Merged, Boxes, Shared, Skips, Nested, Components, Anchors;
    internal double Work;
    internal bool Ready, Partial;
    private readonly List<Component> _parts = new();
    private readonly HashSet<int> _visited = new();
    private readonly IEnumerator<int> _walk;
    internal ToolGunScan(MapEditorObject target)
    {
        Target = target;
        Model = target.GetComponent<SchematicObject>();
        _walk = Inspect().GetEnumerator();
    }

    private IEnumerable<int> Inspect()
    {
        if (!Model) { Visit(Target.transform); yield break; }
        foreach (var s in Model!.MovementTree())
        {
            if (!s) continue;
            Blocks += s.SourceBlocks;
            Auto += s.AutoVisuals;
            Merged += s.MergedVisuals;
            Boxes += s.MergedBoxes;
            Shared += s.SharedColliders;
            Skips += s.SkippedUpdates;
            Work += s.BlockMs;
            if (s != Model) Nested++;
            foreach (var t in s.ObjectFromId.Values)
            {
                if (t) Visit(t);
                yield return 0;
            }
            foreach (var id in s.DecorationNetIds.Values)
            {
                if (id != 0) Ids.Add(id);
                yield return 0;
            }
        }
    }

    private void Light(LightType type, LightShadows shadow, float strength)
    {
        Lights++;
        if (type == LightType.Point) Points++;
        if (type == LightType.Spot) Spots++;
        if (shadow != LightShadows.None && strength > 0) Shadows++;
    }

    private void Visit(Transform t)
    {
        if (!_visited.Add(t.GetInstanceID())) return;
        t.GetComponents(_parts);
        Components += _parts.Count;
        foreach (var c in _parts)
        {
            switch (c)
            {
                case NetworkIdentity n when n.netId != 0: Ids.Add(n.netId); break;
                case ClientSideToyAnchor a when a.NetId != 0:
                    Anchors++;
                    Ids.Add(a.NetId);
                    if (ClientSideToyManager.HudLight(a.NetId) is { } l) Light(l.LightType,l.ShadowType,l.ShadowStrength);
                    break;
                case AdminToys.LightSourceToy light:
                    Light(light.NetworkLightType,light.NetworkShadowType,light.NetworkShadowStrength); break;
                case Collider col when col.enabled && col.gameObject.activeInHierarchy: Colliders++; break;
                case Rigidbody rb: Bodies++; if (!rb.isKinematic) Dynamic++; break;
                case Animator anim:
                    if (anim.isActiveAndEnabled && anim.speed != 0) Running++; else Paused++;
                    break;
                case NativeLiftInstance lift when lift.Runtime is { } runtime:
                    Lifts.Add(runtime);
                    foreach (uint id in runtime.NetworkIds()) if (id != 0) { LiftIds.Add(id); Ids.Add(id); }
                    break;
            }
        }
    }

    private int _steps;
    internal void Advance()
    {
        if (Ready || !Target) return;
        try
        {
            for (int i=0; i<64; i++)
            {
                if (++_steps > 32768) { Partial = true; break; }
                if (!_walk.MoveNext()) break;
                if (i == 63) return;
            }
        }
        catch (InvalidOperationException) { Partial = true; }
        catch (MissingReferenceException) { Partial = true; }
        Ready = true;
        _walk.Dispose();
        _visited.Clear();
        _parts.Clear();
    }

    internal long Bytes, Messages, Poses, States, LiftBytes, LiftPoses, LiftStates;
    internal double Since;
    private HashSet<uint>? _watch;
    internal void Listen()
    {
        if (_watch != null) return;
        _watch = Ids;
        Since = Time.realtimeSinceStartupAsDouble;
        if (_watch.Count > 0) NetworkDiagnostics.OutMessageEvent += Record;
    }

    private void Record(NetworkDiagnostics.MessageInfo m)
    {
        if (m.message is SpawnMessage spawn && _watch!.Contains(spawn.netId))
        {
            Poses += m.count;
            if (LiftIds.Contains(spawn.netId)) { LiftPoses += m.count; LiftBytes += (long)m.count*m.bytes; }
        }
        else if (m.message is EntityStateMessage state && _watch!.Contains(state.netId))
        {
            States += m.count;
            if (LiftIds.Contains(state.netId)) { LiftStates += m.count; LiftBytes += (long)m.count*m.bytes; }
        }
        else return;
        Bytes += (long)m.count * m.bytes;
        Messages += m.count;
    }

    public void Dispose()
    {
        if (_watch != null) NetworkDiagnostics.OutMessageEvent -= Record;
        _watch = null;
        _walk.Dispose();
    }
}