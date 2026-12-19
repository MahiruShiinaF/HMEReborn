using Interactables.Interobjects.DoorUtils;
using Interactables.Interobjects;
using LabApi.Features.Wrappers;
using Mirror;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using RelativePositioning;
using UnityEngine;

namespace ProjectMER.Features.Serializable;

public class SerializableDoor : SerializableObject
{
	public DoorType DoorType { get; set; } = DoorType.Lcz;
	public bool IsOpen { get; set; } = false;
	public bool IsLocked { get; set; } = false;
	public DoorPermissionFlags RequiredPermissions { get; set; } = DoorPermissionFlags.None;
	public bool RequireAll { get; set; } = true;
	public bool IsBreakable { get; set; } = true;

	public override GameObject SpawnOrUpdateObject(Room? room = null, GameObject? instance = null)
	{
		DoorVariant doorVariant;
		Vector3 position = room.GetAbsolutePosition(Position);
		Quaternion rotation = room.GetAbsoluteRotation(Rotation);
		_prevIndex = Index;

		if (instance == null)
		{
			doorVariant = GameObject.Instantiate(PrefabManager.GetDoorPrefab(DoorType, RequiredPermissions));
			if (doorVariant.TryGetComponent(out DoorRandomInitialStateExtension doorRandomInitialStateExtension))
				GameObject.Destroy(doorRandomInitialStateExtension);
		}
		else
		{
			doorVariant = instance.GetComponent<DoorVariant>();
		}

		new ModelPose(PrefabManager.GetDoorPrefab(DoorType, RequiredPermissions).transform)
			.Apply(doorVariant.transform, position, rotation, Scale);

		_prevType = DoorType;
		_prevBreakable = IsBreakable;
		_hadPermissions = RequiredPermissions != DoorPermissionFlags.None;
		SetupDoor(doorVariant);
		
		if (doorVariant.TryGetComponent(out NetIdWaypoint waypointBase))
		{
			waypointBase.SetPosition();
		}

		NetworkServer.UnSpawn(doorVariant.gameObject);
		NetworkServer.Spawn(doorVariant.gameObject);

		return doorVariant.gameObject;
	}

	public void SetupDoor(DoorVariant doorVariant)
	{
		doorVariant.NetworkTargetState = IsOpen;
		doorVariant.ServerChangeLock(DoorLockReason.SpecialDoorFeature, IsLocked);
		doorVariant.RequiredPermissions = new DoorPermissionsPolicy(RequiredPermissions, RequireAll);
		ApplyBreakability(doorVariant, IsBreakable);
	}

	internal static void ApplyBreakability(DoorVariant doorVariant, bool isBreakable)
	{
		// 914 doors are native prefabs with their own lifecycle and must never be
		// changed by the ordinary schematic-door breakability option.
		if (doorVariant.name.Contains("914", StringComparison.OrdinalIgnoreCase) ||
			!doorVariant.TryGetComponent(out Interactables.Interobjects.BreakableDoor breakableDoor) || isBreakable)
			return;

		breakableDoor.IgnoredDamageSources |= DoorDamageType.Grenade | DoorDamageType.Weapon |
			DoorDamageType.Scp096 | DoorDamageType.ParticleDisruptor;
	}

	public override bool RequiresReloading => DoorType != _prevType || IsBreakable != _prevBreakable || base.RequiresReloading ||
		(DoorType is DoorType.Lcz or DoorType.Ez or DoorType.Gate &&
			_hadPermissions != (RequiredPermissions != DoorPermissionFlags.None));

	private bool _hadPermissions;
	private bool _prevBreakable = true;
	internal DoorType _prevType;
}
