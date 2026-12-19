using AdminToys;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Elevators;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProjectMER.Features.Objects;

internal static class ElevatorBindingObject
{
    internal static Transform? Create(SchematicBlockData block, Transform parent, IndependentElevatorLayout? independent)
    {
        // Never put a live map Transform in ObjectFromId: teardown owns all of its entries.
        if (independent == null && IndependentElevatorLayout.GetId(block) != null)
            return null;
        if (!IndependentElevatorLayout.TryReadRole(block.Properties, out var role))
        {
            Logger.Warn($"Elevator binding '{block.Name}' has an invalid Mode.");
            return null;
        }
        bool button = role is ElevatorBindingRole.CabinButton or ElevatorBindingRole.LandingButton or ElevatorBindingRole.Call;
        GameObject anchor;
        if (button)
        {
            var toy = Object.Instantiate(PrefabManager.Interactable);
            toy.NetworkInteractionDuration = 0f;
            toy.NetworkShape = InvisibleInteractableToy.ColliderShape.Box;
            anchor = toy.gameObject;
        }
        else
        {
            var toy = Object.Instantiate(PrefabManager.PrimitiveObject);
            toy.NetworkPrimitiveFlags = PrimitiveFlags.None;
            if (role == ElevatorBindingRole.Cabin) toy.NetworkMovementSmoothing = byte.MaxValue;
            anchor = toy.gameObject;
        }
        anchor.name = block.Name;
        Transform? target = independent != null ? parent : ElevatorBinding.Resolve(block.Properties, parent, anchor);
        if (!target)
        {
            Logger.Warn($"Unavailable elevator binding {block.Name}; skipping its children.");
            Object.Destroy(anchor);
            return null;
        }
        anchor.transform.SetParent(target, false);
        anchor.transform.SetLocalPositionAndRotation(block.Position, Quaternion.Euler(block.Rotation));
        anchor.transform.localScale = block.Scale;
        if (independent != null)
        {
            IndependentElevatorLayout.TryReadLevel(block.Properties, out int level);
            anchor.AddComponent<ElevatorBinding>().BindIndependent(independent, level, button);
            if (role is ElevatorBindingRole.Cabin or ElevatorBindingRole.CabinButton or ElevatorBindingRole.CabinDoor)
                anchor.transform.SetParent(independent.Controller!.Carrier.transform, true);
        }
        Mirror.NetworkServer.Spawn(anchor);
        if (button) anchor.GetComponent<ElevatorBinding>().Subscribe();
        return anchor.transform;
    }
}
