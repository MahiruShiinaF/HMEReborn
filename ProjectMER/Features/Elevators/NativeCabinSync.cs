using HarmonyLib;
using Interactables.Interobjects;
using Mirror;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    // SL 15: ElevatorDoor._group is local prefab data. A fresh independent
    // chamber needs that group until the stock RPC resolves AssignedDoors.
    // An out-of-range sync target prevents UpdateDestination from starting
    // a second, client-side journey (and closing the inner leaves again).
    private const byte NoClientTrip = byte.MaxValue;
    private NetworkIdentity? _openIdentity;
    private static readonly Dictionary<NetworkIdentity, NativeLiftRuntime> OpenOnSpawn = new();

    [HarmonyPatch(typeof(ElevatorChamber), "SerializeSyncVars")]
    private static class CabinState
    {
        private static bool Prefix(ElevatorChamber __instance, NetworkWriter __0, bool __1)
        {
            if (!AlwaysOpenNative.TryGetValue(__instance, out var lift)) return true;
            // Send all three SL15 fields on delta too. Never change the server's
            // destination, waypoint, or group while serializing an observer.
            if (!__1) __0.WriteULong(7UL);
            __0.WriteInt((int)(__1 ? lift._clientDoorGroup : lift._group));
            __0.WriteByte(NoClientTrip);
            __0.WriteByte(__instance.Network_waypointId);
            return false;
        }
    }

    [HarmonyPatch(typeof(NetworkServer), "SendSpawnMessage")]
    private static class OpenCabinOnShow
    {
        private const string Rpc = "System.Void Interactables.Interobjects.ElevatorChamber::ServerSetDestinationInstantly(System.Int32)";
        private static readonly ushort Hash = unchecked((ushort)Rpc.GetStableHashCode());

        private static void Postfix(NetworkIdentity __0, NetworkConnection __1)
        {
            GateClearance.OnShow(__0, __1);
            if (OpenOnSpawn.Count == 0 || !OpenOnSpawn.TryGetValue(__0, out var lift)) return;
            var cab = lift._cabin!;
            // The RPC resolves DestinationLevel (initially zero), opens the
            // stock animator and moves to that landing. Restore the real pose
            // and group immediately, before the first rendered movement tick.
            using var writer = NetworkWriterPool.Get();
            writer.WriteInt(NoClientTrip);
            __1.Send(new RpcMessage {
                netId = cab.netId, componentIndex = cab.ComponentIndex,
                functionHash = Hash, payload = writer.ToArraySegment()
            }, Channels.Reliable);
            var pose = Pose(__0);
            using var state = NetworkWriterPool.Get();
            Compression.CompressVarUInt(state, 1UL << cab.ComponentIndex);
            state.WriteByte(sizeof(int) + 2);
            state.WriteInt((int)lift._group);
            state.WriteByte(NoClientTrip);
            state.WriteByte(cab.Network_waypointId);
            pose.payload = state.ToArraySegment();
            __1.Send(pose, Channels.Reliable);
        }
    }
}
