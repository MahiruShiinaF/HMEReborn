using UnityEngine;
using InventorySystem.Items;
using InventorySystem.Items.Firearms.Attachments;
using InventorySystem.Items.Firearms.Modules;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.CustomHandlers;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Objects;
using FirearmPickup = LabApi.Features.Wrappers.FirearmPickup;

namespace ProjectMER.Events.Handlers.Internal;

internal sealed class PickupRegistration : MonoBehaviour
{
    internal ushort Serial;
    private void OnDestroy() => PickupEventsHandler.Release(this);
}

public class PickupEventsHandler : CustomEventsHandler
{
	internal static readonly Dictionary<ushort, SchematicObject> ButtonPickups = [];
	internal static readonly Dictionary<ushort, int> PickupUsesLeft = [];

	private static readonly Dictionary<ushort, PickupRegistration> Owners = [];

	internal static void Clear()
	{
		Owners.Clear();
		ButtonPickups.Clear();
		PickupUsesLeft.Clear();
	}

	internal static void Release(PickupRegistration owner)
	{
		ushort id = owner.Serial;
		if (!Owners.TryGetValue(id, out var current) || !ReferenceEquals(current, owner)) return;
		Owners.Remove(id);
		ButtonPickups.Remove(id);
		PickupUsesLeft.Remove(id);
	}

	internal static PickupRegistration Register(Pickup pickup, SchematicObject? button = null, int uses = 1)
	{
		if (!pickup.GameObject.TryGetComponent<PickupRegistration>(out var owner))
			owner = pickup.GameObject.AddComponent<PickupRegistration>();
		else Release(owner);
		ushort id = owner.Serial = pickup.Serial;
		if (Owners.TryGetValue(id, out var previous)) Release(previous);
		Owners[id] = owner;
		if (button != null) ButtonPickups[id] = button;
		else PickupUsesLeft[id] = uses;
		return owner;
	}

	private static bool HasOwner(Pickup pickup) =>
		Owners.TryGetValue(pickup.Serial, out var current) && current && current.gameObject == pickup.GameObject;

	private static bool RetainPickup(Pickup pickup)
	{
		if (!PickupUsesLeft.TryGetValue(pickup.Serial, out var uses) || !HasOwner(pickup) ||
		    !pickup.Transform.TryGetComponentInParent(out MapEditorObject _)) return false;
		// Last use follows the native pickup path. A cancelled pickup can still be retried.
		if (uses == 1) return false;
		if (uses > 1) PickupUsesLeft[pickup.Serial] = uses - 1;
		return true;
	}

	public override void OnPlayerSearchingPickup(PlayerSearchingPickupEventArgs ev)
	{
		if (!ButtonPickups.TryGetValue(ev.Pickup.Serial, out SchematicObject schematic) || !schematic || !HasOwner(ev.Pickup))
			return;

		ev.IsAllowed = false;
		Schematic.OnButtonInteracted(new(ev.Pickup, ev.Player, schematic));
	}

	public override void OnPlayerPickingUpItem(PlayerPickingUpItemEventArgs ev)
	{
		if (!ev.IsAllowed || !RetainPickup(ev.Pickup)) return;
		ev.IsAllowed = false;
		ev.Pickup.IsInUse = false;

		Item item = ev.Player.AddItem(ev.Pickup.Type, ItemAddReason.PickedUp)!;
		if (ev.Pickup is not FirearmPickup firearmPickup || item is not FirearmItem firearmItem)
			return;

		firearmItem.Base.ApplyAttachmentsCode(firearmPickup.AttachmentCode, false);
		if (firearmItem.Base.TryGetModule(out MagazineModule magazineModule))
		{
			magazineModule.MagazineInserted = true;
			magazineModule.AmmoStored = magazineModule.AmmoMax;
			magazineModule.ServerResyncData();
		}
		else if (firearmItem.Base.TryGetModule(out CylinderAmmoModule cylinderAmmoModule))
		{
			cylinderAmmoModule.ServerModifyAmmo(cylinderAmmoModule.AmmoMax);
			cylinderAmmoModule.ServerResync();
		}
	}

	public override void OnPlayerPickingUpAmmo(PlayerPickingUpAmmoEventArgs ev)
	{
		if (!ev.IsAllowed || !RetainPickup(ev.Pickup)) return;
		ev.IsAllowed = false;
		ev.Pickup.IsInUse = false;
		ev.Player.AddAmmo(ev.AmmoType, ev.AmmoAmount);
	}
}
