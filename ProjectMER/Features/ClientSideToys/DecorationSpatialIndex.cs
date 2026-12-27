using LabApi.Features.Wrappers;
using MEC;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace ProjectMER.Features.ClientSideToys;

// Group siblings in local space so dragging or rescaling a model never rebuilds its grid.
internal static class DecorationSpatialIndex
{
    private readonly record struct Key(uint Parent, Vector3Int Cell, int Range);
    private sealed class Bucket(Transform parent, int range)
    {
        internal readonly Transform Parent = parent;
        internal readonly int Range = range;
        internal readonly Dictionary<uint, ClientSideAdminToy> Items = [];
        internal Dictionary<Player, OpaqueWalls.Sample>? Occlusion;
        internal readonly HashSet<Player> Viewers = [];
        internal readonly HashSet<Player> Dimmed = [];
        internal bool Light => Range == 96;
        internal readonly Dictionary<uint, List<uint>>? Groups = range == 96 ? [] : null;
        internal readonly Dictionary<(Vector3, float, Color, float), List<uint>>? Sources = range == 96 ? [] : null;
        internal readonly Dictionary<Player, float> Leaving = [];
        internal Vector3Int Grid;
        internal bool Indexed;
        internal Bounds Local, World;
        internal Matrix4x4 LastMatrix;
        internal bool Dirty = true, Refit;
        internal float Radius;

        internal void Refresh()
        {
            if (!Parent) return;

            var matrix = Parent.localToWorldMatrix;
            if (!Dirty && LastMatrix.Equals(matrix)) return;
            Dirty = false;
            if (Refit)
            {
                bool first = true;
                foreach (var toy in Items.Values)
                {
                    float radius = toy is ClientSideLightSourceToy lamp ? lamp.LightRange : toy.Scale.magnitude;
                    var bounds = new Bounds(toy.LocalPosition, Vector3.one * radius * 2);
                    if (first) Local = bounds;
                    else Local.Encapsulate(bounds);
                    first = false;
                }
                Refit = false;
            }
            LastMatrix = matrix;
            // Transform the complete AABB, including rotated, negative and nonuniform parent scales.
            var e = Local.extents;
            var x = matrix.MultiplyVector(Vector3.right * e.x);
            var y = matrix.MultiplyVector(Vector3.up * e.y);
            var z = matrix.MultiplyVector(Vector3.forward * e.z);
            static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
            World = new Bounds(matrix.MultiplyPoint3x4(Local.center), 2 * (Abs(x) + Abs(y) + Abs(z)));
            var axes = Abs(matrix.lossyScale);
            float scale = Mathf.Max(1, Mathf.Max(axes.x, Mathf.Max(axes.y, axes.z)));
            Radius = Range * scale;
            Unindex(this);
            Grid = WorldCell(World.center);
            if (World.extents.magnitude + Radius + 24 <= 192f)
            {
                if (!GridCells.TryGetValue(Grid, out var list)) GridCells.Add(Grid, list = []);
                list.Add(this);
            }
            else Large.Add(this);
            Indexed = true;
        }
    }

    private static readonly Dictionary<Vector3Int, HashSet<Bucket>> GridCells = [];
    private static readonly HashSet<Bucket> Large = [];
    private static readonly Dictionary<Player, HashSet<Bucket>> Visible = [];
    private static readonly List<Bucket> Previous = [];
    private static Vector3Int WorldCell(Vector3 point) => Vector3Int.FloorToInt(point / 96f);

    private static void Unindex(Bucket bucket)
    {
        if (!bucket.Indexed || Large.Remove(bucket)) return;
        var list = GridCells[bucket.Grid];
        list.Remove(bucket);
        if (list.Count == 0) GridCells.Remove(bucket.Grid);
    }

    private static readonly Dictionary<Key, Bucket> Cells = [];
    private static readonly Dictionary<uint, Key> Owners = [];
    private static CoroutineHandle _loop;
    internal static int Count => Owners.Count;
    internal static int CellCount => Cells.Count;
    internal static bool Wanted(Player player, uint id)
    {
        if (!Owners.TryGetValue(id, out var key)) return true;
        var b = Cells[key];
        return b.Viewers.Contains(player) && (!b.Light || !b.Dimmed.Contains(player) ||
            !b.Groups!.TryGetValue(id, out var group) || group[0] == id);
    }

    internal static int LightCopies(Player player, uint id)
    {
        if (!Owners.TryGetValue(id, out var key)) return 0;
        var b = Cells[key];
        if (!b.Light || !b.Dimmed.Contains(player)) return 0;
        return b.Groups!.TryGetValue(id, out var group) ? group.Count : 1;
    }

    internal static void Add(ClientSideAdminToy toy, Transform parent, int tier, Vector3Int? cell)
    {
        var light = toy as ClientSideLightSourceToy;
        float size = light?.LightRange ?? toy.Scale.magnitude;
        int range = light != null ? 96 : tier > 0 ? tier : size <= .35f ? 72 : 144;
        // Preserve merged silhouettes. Only small opaque surface detail drops out early.
        if (light == null && ProjectMER.Singleton.Config!.DetailLod && toy is ClientSidePrimitive { Color.a: 1f })
            range = size <= .12f ? 48 : size > .35f && size <= .65f ? 108 : range;
        var key = new Key(toy.ParentNetId, cell ?? Vector3Int.FloorToInt(toy.LocalPosition / 16f), range);
        if (!Cells.TryGetValue(key, out var bucket)) Cells[key] = bucket = new Bucket(parent, range);
        var bounds = new Bounds(toy.LocalPosition, Vector3.one * size * 2);
        if (bucket.Items.Count == 0) bucket.Local = bounds;
        else bucket.Local.Encapsulate(bounds);
        bucket.Dirty = true;
        // Identical co-located point lights add linearly once shadows are off.
        if (light is { LightType: LightType.Point } && float.IsFinite(light.LightIntensity))
        {
            var signature = (light.LocalPosition, light.LightRange, light.LightColor, light.LightIntensity);
            if (!bucket.Sources!.TryGetValue(signature, out var group)) bucket.Sources.Add(signature, group = []);
            group.Add(light.NetId);
            bucket.Groups!.Add(light.NetId, group);
            if (group.Count > 1)
                foreach (var viewer in bucket.Dimmed) ClientSideToyManager.Enqueue(viewer, bucket.Items[group[0]]);
        }
        bucket.Items.Add(toy.NetId, toy);
        Owners.Add(toy.NetId, key);
        if (!_loop.IsRunning) _loop = Timing.RunCoroutine(Run());
    }

    internal static void Remove(uint id)
    {
        if (!Owners.Remove(id, out var key)) return;
        var bucket = Cells[key];
        bucket.Items.Remove(id, out var removed);
        if (bucket.Light && bucket.Groups!.Remove(id, out var group))
        {
            group.Remove(id);
            if (group.Count == 0)
            {
                var light = (ClientSideLightSourceToy)removed!;
                bucket.Sources!.Remove((light.LocalPosition, light.LightRange, light.LightColor, light.LightIntensity));
            }
            else foreach (var viewer in bucket.Dimmed)
                ClientSideToyManager.Enqueue(viewer, bucket.Items[group[0]]);
        }
        if (bucket.Items.Count != 0)
        {
            bucket.Refit = bucket.Dirty = true;
            return;
        }
        Unindex(bucket);
        foreach (var player in bucket.Viewers) Visible[player].Remove(bucket);
        Cells.Remove(key);
    }

    internal static void CollectStale(HashSet<Player> stale)
    {
        foreach (var player in Visible.Keys)
            if (player.IsDestroyed || player.ConnectionToClient == null) stale.Add(player);
    }

    internal static void RemovePlayer(Player player)
    {
        foreach (var cell in Cells.Values) cell.Occlusion?.Remove(player);
        if (!Visible.Remove(player, out var views)) return;
        foreach (var bucket in views)
        {
            bucket.Viewers.Remove(player);
            bucket.Dimmed.Remove(player);
            bucket.Leaving.Remove(player);
        }
    }

    internal static void Clear()
    {
        Timing.KillCoroutines(_loop);
        _loop = default;
        GridCells.Clear();
        Visible.Clear();
        Large.Clear();
        Previous.Clear();
        Cells.Clear();
        Owners.Clear();
        OpaqueWalls.Clear();
        _fallbackUntil = 0;
    }

    private static float _fallbackUntil;
    internal static bool Recovering => Time.unscaledTime < _fallbackUntil;

    internal static void Recover(string reason)
    {
        if (!Recovering) Logger.Warn($"[HMER] Using full visibility for 30s: {reason}");
        _fallbackUntil = Time.unscaledTime + 30;
        Previous.Clear();
        foreach (var player in Player.ReadyList)
            if (player != null && !player.IsDestroyed && !player.IsNpc && !player.IsDummy)
                Update(player, null);
    }

    private static IEnumerator<float> Run()
    {
        while (Cells.Count != 0)
        {
            yield return Timing.WaitForSeconds(.25f);
            try
            {
                if (!Recovering)
                    foreach (var bucket in Cells.Values) bucket.Refresh();
                foreach (var player in Player.ReadyList)
                {
                    if (player == null || player.IsDestroyed || player.IsNpc || player.IsDummy) continue;
                    bool full = Recovering || !player.IsAlive || player.RoleBase is not IFpcRole ||
                        player.Role is RoleTypeId.Filmmaker or RoleTypeId.Overwatch or RoleTypeId.Scp079 ||
                        ProjectMER.Singleton.Config is not { AutoOptimization: true, StreamDecorations: true };
                    Update(player, full ? null : player.Camera.position);
                }
            }
            catch (Exception ex) { Recover(ex.Message); }
        }
    }

    // A null viewpoint denotes a spectator or another unrestricted camera.
    internal static void Update(Player player, Vector3? viewpoint)
    {
        if (!Visible.TryGetValue(player, out var views)) Visible.Add(player, views = []);
        if (Recovering) viewpoint = null;
        Vector3 position = viewpoint.GetValueOrDefault();
        bool occlude = viewpoint.HasValue && ProjectMER.Singleton.Config!.OccludeDecorations;
        bool Hidden(Bucket b) => occlude && !b.Light && OpaqueWalls.HasWalls &&
            OpaqueWalls.Covered(player, position, b.World, b.Occlusion ??= []);
        bool Shadows(Bucket b, float distanceSq)
        {
            if (!b.Light) return false;
            float limit = b.Dimmed.Contains(player) ? 32 : 48;
            return distanceSq > limit * limit ? b.Dimmed.Add(player) : b.Dimmed.Remove(player);
        }
        float now = Time.unscaledTime;

        // Previously visible cells may now lie outside the query, e.g. after a teleport.
        Previous.AddRange(views);
        foreach (var b in Previous)
        {
            float leave = b.Radius + 24;
            float distanceSq = viewpoint.HasValue && b.Parent ? b.World.SqrDistance(position) : 0;
            if (!viewpoint.HasValue || !b.Parent || (distanceSq <= leave * leave && !Hidden(b)))
            {
                if (Shadows(b, distanceSq))
                    foreach (var item in b.Items.Values) ClientSideToyManager.Enqueue(player, item);
                b.Leaving.Remove(player);
                continue;
            }
            if (!b.Leaving.TryGetValue(player, out float since)) b.Leaving.Add(player, now);
            else if (now - since >= 2f)
            {
                views.Remove(b);
                b.Viewers.Remove(player);
                b.Dimmed.Remove(player);
                b.Leaving.Remove(player);
                foreach (var item in b.Items.Values) ClientSideToyManager.Enqueue(player, item);
            }
        }
        Previous.Clear();

        void Visit(Bucket b)
        {
            if (views.Contains(b)) return;
            float distanceSq = viewpoint.HasValue && b.Parent ? b.World.SqrDistance(position) : 0;
            if (distanceSq > b.Radius * b.Radius || Hidden(b)) return;
            Shadows(b, distanceSq);
            int priority = distanceSq <= 32 * 32 ? 1 : distanceSq <= 72 * 72 ? 2 : 3;
            views.Add(b);
            b.Viewers.Add(player);
            foreach (var item in b.Items.Values) ClientSideToyManager.Enqueue(player, item, priority);
        }

        if (!viewpoint.HasValue || Cells.Count <= 125)
        {
            foreach (var b in Cells.Values) Visit(b);
            return;
        }
        var center = WorldCell(position);
        for (int x = -2; x <= 2; x++)
        for (int y = -2; y <= 2; y++)
        for (int z = -2; z <= 2; z++)
            if (GridCells.TryGetValue(center + new Vector3Int(x, y, z), out var list))
                foreach (var b in list) Visit(b);
        foreach (var b in Large) Visit(b);
    }
}
