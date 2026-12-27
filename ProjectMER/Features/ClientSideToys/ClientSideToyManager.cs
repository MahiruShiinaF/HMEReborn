using LabApi.Features.Wrappers;
using Mirror;
using MEC;

namespace ProjectMER.Features.ClientSideToys;

public static class ClientSideToyManager
{
    private static readonly Dictionary<uint, ClientSideAdminToy> Toys = [];
    private static readonly Dictionary<Player, HashSet<uint>> SpawnedNetIds = [];

    private static readonly Dictionary<Player, Dictionary<uint, int>> Dimmed = [];
    private static readonly LinkedList<ClientSideAdminToy> Order = new();
    private static readonly Dictionary<uint, LinkedListNode<ClientSideAdminToy>> Nodes = [];
    private sealed class Outbox(Player player)
    {
        internal readonly Player Player = player;
        internal readonly HashSet<uint> Ids = [];
        // Keep non-streamed objects and hide messages ahead of decorative detail.
        private readonly Queue<ClientSideAdminToy>[] _queues = [new(), new(), new(), new()];
        internal int Bytes;
        internal readonly Dictionary<uint, int> Retries = [];
        internal void Add(ClientSideAdminToy toy, int priority) => _queues[priority].Enqueue(toy);
        internal void Prune()
        {
            foreach (var q in _queues)
            {
                for (int i = q.Count; i > 0; --i)
                {
                    var toy = q.Dequeue();
                    if (Toys.TryGetValue(toy.NetId, out var current) && ReferenceEquals(current, toy)) q.Enqueue(toy);
                    else { Ids.Remove(toy.NetId); Retries.Remove(toy.NetId); }
                }
            }
        }
        internal Queue<ClientSideAdminToy> Next()
        {
            foreach (var q in _queues)
                if (q.Count != 0) return q;
            throw new InvalidOperationException("Empty toy queue");
        }
    }

    private static readonly Dictionary<Player, Outbox> Pending = [];
    private static readonly Queue<Outbox> Ready = new();
    private static readonly List<Outbox> Deferred = [];
    private static CoroutineHandle _sender;
    internal static long Hidden { get; private set; }
    internal static bool Sent(Player player, uint id) =>
        SpawnedNetIds.TryGetValue(player, out var sent) && sent.Contains(id);
    internal static ClientSideLightSourceToy? HudLight(uint id) => Toys.TryGetValue(id, out var t) ? t as ClientSideLightSourceToy : null;
    internal static int Count => Toys.Count;
    internal static int Backlog
    {
        get
        {
            int count = 0;
            foreach (var box in Pending.Values) count += box.Ids.Count;
            return count;
        }
    }

    private static readonly HashSet<Player> Stale = [];
    internal static void Sweep()
    {
        foreach (var player in SpawnedNetIds.Keys)
            if (player.IsDestroyed || player.ConnectionToClient == null) Stale.Add(player);
        foreach (var box in Pending.Values)
        {
            if (box.Player.IsDestroyed || box.Player.ConnectionToClient == null) Stale.Add(box.Player);
            else box.Prune();
        }
        DecorationSpatialIndex.CollectStale(Stale);
        foreach (var player in Stale) RemovePlayer(player);
        Stale.Clear();
    }
    internal static long Delivered { get; private set; }

    internal static void Enqueue(Player player, ClientSideAdminToy toy, int priority = 0)
    {
        if (!Pending.TryGetValue(player, out var box))
        {
            Pending.Add(player, box = new(player));
            Ready.Enqueue(box);
        }
        if (!box.Ids.Add(toy.NetId)) return;
        box.Add(toy, priority);
        if (!_sender.IsRunning) _sender = Timing.RunCoroutine(SendFrames());
    }

    // A message larger than the limit can go alone, so no queue stalls forever.
    private static bool Full(int limit, int used, int bytes) =>
        limit > 0 && used > 0 && bytes > limit - used;

    private static IEnumerator<float> SendFrames()
    {
        while (Ready.Count != 0)
        {
            yield return Timing.WaitForOneFrame;
            var config = ProjectMER.Singleton.Config!;
            int budget = UnityEngine.Mathf.Clamp(config.ClientToySendsPerFrame, 1, 4096);
            budget = Math.Max(1, (int)(budget * SpawnFrameScheduler.Scale));
            int total = 0;
            foreach (var q in Ready) q.Bytes = 0;
            // Feed small player-local bursts to Mirror's reliable batcher; keep
            // standard messages and diagnostics intact for unmodified clients.
            int burst = 0;
            while (budget-- > 0 && Ready.Count > 0)
            {
                var box = Ready.Peek();
                var player = box.Player;
                if (!Pending.TryGetValue(player, out var active) || active != box)
                {
                    Ready.Dequeue();
                    continue;
                }
                if (player.IsDestroyed || player.ConnectionToClient == null)
                {
                    Ready.Dequeue();
                    RemovePlayer(player);
                    continue;
                }
                if (box.Ids.Count == 0)
                {
                    Pending.Remove(player);
                    Ready.Dequeue();
                    continue;
                }
                var queue = box.Next();
                var toy = queue.Peek();
                bool retry = false;
                try
                {
                    bool known = SpawnedNetIds.TryGetValue(player, out var sent) && sent.Contains(toy.NetId);
                    bool wanted = DecorationSpatialIndex.Wanted(player, toy.NetId);
                    int copies = wanted && toy is ClientSideLightSourceToy
                        ? DecorationSpatialIndex.LightCopies(player, toy.NetId) : 0;
                    if (copies == 1 && toy is ClientSideLightSourceToy { ShadowType: UnityEngine.LightShadows.None }) copies = 0;
                    int previous = 0;
                    if (Dimmed.TryGetValue(player, out var dimmed)) dimmed.TryGetValue(toy.NetId, out previous);
                    if ((known != wanted || (known && previous != copies)) &&
                        Toys.TryGetValue(toy.NetId, out var current) && ReferenceEquals(current, toy))
                    {
                        var variant = copies > 0 ? ((ClientSideLightSourceToy)toy).WithoutShadows(copies) : toy;
                        // Changing a light variant is a reliable destroy + spawn pair.
                        int bytes = (wanted ? variant.MessageBytes : 0) + (known ? 6 : 0);
                        if (Full(config.ClientToyBytesPerPlayerFrame, box.Bytes, bytes))
                        {
                            burst = 0;
                            Deferred.Add(Ready.Dequeue());
                            continue;
                        }
                        if (Full(config.ClientToyBytesPerFrame, total, bytes))
                        {
                            // A small global budget may end halfway through a burst.
                            // Start next frame with another player if this one already sent.
                            if (box.Bytes > 0 && Ready.Count > 1) Ready.Enqueue(Ready.Dequeue());
                            break;
                        }
                        if (known)
                        {
                            toy.Destroy(player.ConnectionToClient);
                            sent!.Remove(toy.NetId);
                            dimmed?.Remove(toy.NetId);
                            if (!wanted) Hidden++;
                        }
                        if (wanted)
                        {
                            Spawn(player, variant);
                            if (copies > 0)
                            {
                                if (dimmed == null) Dimmed.Add(player, dimmed = []);
                                dimmed.Add(toy.NetId, copies);
                            }
                        }
                        total += bytes;
                        box.Bytes += bytes;
                    }
                }
                catch (Exception e)
                {
                    box.Retries.TryGetValue(toy.NetId, out int attempts);
                    if (attempts < 2)
                    {
                        box.Retries[toy.NetId] = attempts + 1;
                        retry = true;
                    }
                    else Logger.Warn($"Client toy {toy.NetId} send failed: {e.Message}");
                }
                if (retry)
                {
                    Deferred.Add(Ready.Dequeue());
                    continue;
                }
                box.Retries.Remove(toy.NetId);
                queue.Dequeue();
                box.Ids.Remove(toy.NetId);
                if (box.Ids.Count > 0 && ++burst < 8 && budget > 0) continue;
                burst = 0;
                Ready.Dequeue();
                if (box.Ids.Count != 0) Ready.Enqueue(box);
                else Pending.Remove(player);
            }
            foreach (var box in Deferred) Ready.Enqueue(box);
            Deferred.Clear();
        }
    }

    public static void Register(ClientSideAdminToy toy) => Register(toy, null);

    internal static void Register(ClientSideAdminToy toy, UnityEngine.Transform? spatialParent, int tier = 0, UnityEngine.Vector3Int? cell = null)
    {
        if (Toys.ContainsKey(toy.NetId)) Unregister(toy.NetId);
        Toys.Add(toy.NetId, toy);
        Nodes.Add(toy.NetId, Order.AddLast(toy));
        if (spatialParent && toy is ClientSidePrimitive or ClientSideLightSourceToy)
            DecorationSpatialIndex.Add(toy, spatialParent!, tier, cell);
        foreach (Player player in Player.ReadyList)
            if (player != null && !player.IsDestroyed && !player.IsDummy && !player.IsNpc &&
                DecorationSpatialIndex.Wanted(player, toy.NetId)) Enqueue(player, toy);
    }

    public static void SpawnFor(Player player)
    {
        if (player == null || player.IsDestroyed || player.IsDummy || player.IsNpc)
            return;

        // Preserve pending transitions. Enqueue coalesces duplicates, including join-time replays.
        SpawnedNetIds.TryGetValue(player, out var sent);
        foreach (var toy in Order)
            if ((sent == null || !sent.Contains(toy.NetId)) && DecorationSpatialIndex.Wanted(player, toy.NetId))
                Enqueue(player, toy);
    }

    internal static bool Exists(uint id) => Toys.ContainsKey(id);

    public static void Unregister(uint netId)
    {
        OpaqueWalls.Remove(netId);
        DecorationSpatialIndex.Remove(netId);
        if (Nodes.Remove(netId, out var node)) Order.Remove(node);
        if (Toys.Remove(netId, out ClientSideAdminToy? toy))
            DestroyTracked(toy);
    }

    public static void RemovePlayer(Player player)
    {
        DecorationSpatialIndex.RemovePlayer(player);
        Pending.Remove(player);
        Dimmed.Remove(player);
        SpawnedNetIds.Remove(player);
    }

    public static void Clear()
    {
        foreach (ClientSideAdminToy toy in Toys.Values)
            DestroyTracked(toy);

        Timing.KillCoroutines(_sender);
        _sender = default;
        DecorationSpatialIndex.Clear();
        Deferred.Clear();
        Stale.Clear();
        Hidden = 0;
        Pending.Clear();
        Ready.Clear();
        Order.Clear();
        Nodes.Clear();
        Toys.Clear();
        Dimmed.Clear();
        SpawnedNetIds.Clear();
    }

    private static void Spawn(Player player, ClientSideAdminToy toy)
    {
        if (!SpawnedNetIds.TryGetValue(player, out HashSet<uint>? netIds))
        {
            netIds = [];
            SpawnedNetIds.Add(player, netIds);
        }

        if (netIds.Contains(toy.NetId)) return;
        toy.Spawn(player.ConnectionToClient);
        netIds.Add(toy.NetId);
        Delivered++;
    }

    private static void DestroyTracked(ClientSideAdminToy toy)
    {
        ObjectDestroyMessage message = new() { netId = toy.NetId };
        foreach ((Player player, HashSet<uint> netIds) in SpawnedNetIds)
        {
            if (Dimmed.TryGetValue(player, out var dimmed)) dimmed.Remove(toy.NetId);
            if (!netIds.Remove(toy.NetId) || player == null || player.IsDestroyed ||
                player.ConnectionToClient == null)
                continue;

            try { player.ConnectionToClient.Send(message); }
            catch (Exception ex) { Logger.Warn($"Client toy destroy failed: {ex.Message}"); }
        }
    }
}
