using HarmonyLib;
using Interactables.Interobjects.DoorUtils;
using Mirror;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using EventType = Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.OpenerEventType;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    // A borrowed map lift must retain its original warhead rules.
    private bool Custom => !_disposed && _settings.Mode != "ReplaceNative";
    internal static bool Sheltered(Vector3 position)
    {
        foreach (var lift in NativeLiftInstance.Runtimes)
            if (lift.Custom && lift._cabin && lift._cabin!.WorldspaceBounds.Contains(position))
                return true;
        return false;
    }

    internal static void AfterDetonation()
    {
        // The native explosion adds Warhead to every elevator, even above ground.
        // Preserve all other bits, including admin and plugin-owned locks.
        foreach (var lift in NativeLiftInstance.Runtimes)
        {
            if (!lift.Custom) continue;
            foreach (var door in lift._doors) ClearWarheadLock(door);
            ClearWarheadLock(lift._inner);
            lift.Wake();
        }
    }

    private static void ClearWarheadLock(DoorVariant? door)
    {
        const int flag = (int)DoorLockReason.Warhead;
        if (door && (door!.ActiveLocks & flag) != 0)
            door.NetworkActiveLocks = (ushort)(door.ActiveLocks & ~flag);
    }

    // Do not let countdown events force the cabin or both landings open.
    [HarmonyPatch(typeof(DoorEventOpenerExtension), "Trigger")]
    private static class Countdown
    {
        private static bool Prefix(DoorEventOpenerExtension __instance, EventType __0)
        {
            if (__0 is not (EventType.WarheadStart or EventType.WarheadCancel)) return true;
            var door = __instance.TargetDoor;
            if (!door) return true;
            foreach (var lift in NativeLiftInstance.Runtimes)
                if (lift.Custom && (lift._doors[0] == door || lift._doors[1] == door || lift._inner == door))
                    return false;
            return true;
        }
    }

    // SL 15 bundles camera shake, the fog trigger and OnDetonated into one RPC.
    // Filter that single message, leaving the global countdown and round state intact.
    [HarmonyPatch(typeof(AlphaWarheadController), nameof(AlphaWarheadController.RpcDetonate))]
    private static class DetonationEffects
    {
        private const string Signature = "System.Void AlphaWarheadController::RpcDetonate(System.Boolean)";
        private static bool Prefix(AlphaWarheadController __instance, bool __0)
        {
            if (!NetworkServer.active || !__instance.isServer || !NativeLiftInstance.HasLifts) return true;
            using var writer = NetworkWriterPool.Get();
            writer.WriteBool(__0);
            var rpc = new RpcMessage {
                netId = __instance.netId, componentIndex = __instance.ComponentIndex,
                functionHash = unchecked((ushort)Signature.GetStableHashCode()),
                payload = writer.ToArraySegment()
            };
            foreach (var conn in __instance.netIdentity.observers.Values)
            {
                if (!conn.isReady) continue;
                if (conn.identity && ReferenceHub.TryGetHub(conn.identity.gameObject, out var hub) &&
                    hub.roleManager.CurrentRole is IFpcRole role && Sheltered(role.FpcModule.Position)) continue;
                conn.Send(rpc, Channels.Reliable);
            }
            return false;
        }
    }
}
