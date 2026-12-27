using Interactables;
using Interactables.Verification;
using Interactables.Interobjects;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

// LabAPI may report the cabin panel for a landing, so verify ownership against the actual hit.
internal static class NativeLiftPanelRouter
{
    private static readonly Dictionary<ElevatorChamber, NativeLiftRuntime> Owners = new();
    private static readonly RaycastHit[] Hits = new RaycastHit[32];

    internal static void Register(ElevatorChamber owner, NativeLiftRuntime runtime)
    {
        Owners.Add(owner, runtime);
        if (Owners.Count == 1)
            PlayerEvents.InteractingElevator += Route;
    }

    internal static void Unregister(ElevatorChamber owner)
    {
        if (Owners.Remove(owner) && Owners.Count == 0)
            PlayerEvents.InteractingElevator -= Route;
    }

    private static void Route(PlayerInteractingElevatorEventArgs e)
    {
        if (!e.IsAllowed) return;
        var owner = e.Elevator.Base;
        if (!owner || !Owners.TryGetValue(owner, out var runtime)) return;
        if (runtime.NativeGateB)
        {
            if (!runtime.Control.PermitNative(e.Panel, e.Player)) e.IsAllowed = false;
            return;
        }
        // Consume the native action so a double press cannot queue a return trip.
        e.IsAllowed = false;
        var camera = e.Player.Camera;
        if (!camera) return;
        int count = Physics.RaycastNonAlloc(camera.position, camera.forward, Hits,
            StandardDistanceVerification.DefaultMaxDistance, InteractionCoordinator.RaycastMask, QueryTriggerInteraction.UseGlobal);
        if (count == Hits.Length) return;

        float nearest = float.PositiveInfinity;
        ElevatorPanel? hit = null;
        for (int i = 0; i < count; i++)
        {
            var h = Hits[i];
            if (h.distance >= nearest || h.collider.transform.IsChildOf(e.Player.ReferenceHub.transform)) continue;
            var panel = h.collider.GetComponentInParent<ElevatorPanel>();

            hit = panel;
            nearest = h.distance;
        }
        if (!hit || !hit!.isActiveAndEnabled || hit.AssignedChamber != owner)
        {
            if (NativeLiftMetrics.Collecting) Logger.Info($"[Lift7779] input group={owner.AssignedGroup} no visible panel");
            return;
        }
        var landing = hit.GetComponentInParent<ElevatorDoor>();
        bool accepted = runtime.Control.Press(landing, e.Player);
        if (NativeLiftMetrics.Collecting)
            Logger.Info($"[Lift7779] input group={owner.AssignedGroup} level={owner.DestinationLevel} source={(landing ? "landing" : "cabin")} panel={hit.ColliderId} accepted={accepted} target={runtime.Control.TargetFloor}");
    }

    // Busy landings normally skip LabAPI entirely. Keep the ordinary event
    // and the same distance/visibility checks for an opted-in queue.
    [HarmonyLib.HarmonyPatch(typeof(ElevatorDoor),nameof(ElevatorDoor.ServerInteract))]
    private static class LandingInteraction
    {
        private static bool Prefix(ElevatorDoor __instance,ReferenceHub __0,ref byte __1)
        {
            var car=__instance.Chamber;
            if (!car || !Owners.TryGetValue(car, out var runtime)) return true;
            // The coordinator has checked the actual door and distance. Normalize
            // a relocated id before Chamber.ServerInteract looks up the panel.
            if (!InteractableCollider.TryGetCollider(__instance, __1, out var hit) ||
                hit is not ElevatorPanel panel || panel.AssignedChamber != car || panel.Target != __instance)
                return false;
            __1 = panel.ColliderId;
            if (runtime.NativeGateB || !runtime.Control.AcceptQueue) return true;
            PlayerEvents.OnInteractingElevator(new PlayerInteractingElevatorEventArgs(__0,car,panel));
            return false;
        }
    }
}
