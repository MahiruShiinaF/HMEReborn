using LabApi.Features.Wrappers;
using Mirror;
using MEC;

namespace ProjectMER.Features.ClientSideToys;

public static class ClientSideToyManager
{
    private static readonly Dictionary<uint, ClientSideAdminToy> Toys = [];
    private static readonly Dictionary<Player, HashSet<uint>> SpawnedNetIds = [];

    private static readonly LinkedList<ClientSideAdminToy> Order = new();
    private static readonly Dictionary<uint, LinkedListNode<ClientSideAdminToy>> Nodes = [];
    private static readonly Dictionary<Player, Queue<ClientSideAdminToy>> Pending = [];
    private static readonly Queue<Player> Ready = new();
    private static CoroutineHandle _sender;
    internal static int Count => Toys.Count;
    internal static int Backlog => Pending.Values.Sum(q => q.Count);
    internal static long Delivered { get; private set; }

    private static void Enqueue(Player player, ClientSideAdminToy toy)
    {
        if (player == null || player.IsDestroyed || player.IsDummy || player.IsNpc) return;
        if (!Pending.TryGetValue(player, out var queue))
        {
            Pending.Add(player, queue = new());
            Ready.Enqueue(player);
        }
        queue.Enqueue(toy);
        if (!_sender.IsRunning) _sender = Timing.RunCoroutine(SendFrames());
    }

    private static IEnumerator<float> SendFrames()
    {
        while (Ready.Count != 0)
        {
            yield return Timing.WaitForOneFrame;
            int budget = UnityEngine.Mathf.Clamp(ProjectMER.Singleton.Config?.ClientToySendsPerFrame ?? 256, 1, 4096);
            budget = Math.Max(1, (int)(budget * SpawnFrameScheduler.Scale));
            while (budget-- > 0 && Ready.Count > 0)
            {
                var player = Ready.Dequeue();
                if (!Pending.TryGetValue(player, out var queue)) continue;
                if (player.IsDestroyed || player.ConnectionToClient == null)
                {
                    RemovePlayer(player);
                    continue;
                }
                var toy = queue.Dequeue();
                if (queue.Count > 0) Ready.Enqueue(player);
                else Pending.Remove(player);
                if (!Toys.TryGetValue(toy.NetId, out var current) || !ReferenceEquals(current, toy)) continue;
                try { Spawn(player, toy); }
                catch (Exception e) { Logger.Warn($"Client toy {toy.NetId} send failed: {e.Message}"); }
            }
        }
    }

    public static void Register(ClientSideAdminToy toy)
    {
        if (Toys.ContainsKey(toy.NetId)) Unregister(toy.NetId);
        Toys.Add(toy.NetId, toy);
        Nodes.Add(toy.NetId, Order.AddLast(toy));
        foreach (Player player in Player.ReadyList)
            Enqueue(player, toy);
    }

    public static void SpawnFor(Player player)
    {
        if (player == null || player.IsDestroyed || player.IsDummy || player.IsNpc)
            return;

        if (Pending.TryGetValue(player, out var queue)) queue.Clear();
        SpawnedNetIds.TryGetValue(player, out var sent);
        foreach (var toy in Order)
            if (sent == null || !sent.Contains(toy.NetId)) Enqueue(player, toy);
        if (queue?.Count == 0) Pending.Remove(player);
    }

    public static void Unregister(uint netId)
    {
        if (Nodes.Remove(netId, out var node)) Order.Remove(node);
        if (Toys.Remove(netId, out ClientSideAdminToy? toy))
            DestroyTracked(toy);
    }

    public static void RemovePlayer(Player player)
    {
        Pending.Remove(player);
        SpawnedNetIds.Remove(player);
    }

    public static void Clear()
    {
        foreach (ClientSideAdminToy toy in Toys.Values)
            DestroyTracked(toy);

        Timing.KillCoroutines(_sender);
        _sender = default;
        Pending.Clear();
        Ready.Clear();
        Order.Clear();
        Nodes.Clear();
        Toys.Clear();
        SpawnedNetIds.Clear();
    }

    private static void Spawn(Player player, ClientSideAdminToy toy)
    {
        if (player == null || player.IsDestroyed || player.IsDummy || player.IsNpc)
            return;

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
            if (!netIds.Remove(toy.NetId) || player == null || player.IsDestroyed ||
                player.ConnectionToClient == null)
                continue;

            try { player.ConnectionToClient.Send(message); }
            catch (Exception ex) { Logger.Warn($"Client toy destroy failed: {ex.Message}"); }
        }
    }
}
