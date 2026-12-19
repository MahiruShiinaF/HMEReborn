using CommandSystem;
using LabApi.Features.Networking;
using LabApi.Features.Permissions;
using LabApi.Features.Wrappers;
using MapGeneration.Distributors;
using MEC;
using Mirror;
using ProjectMER.Features;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.Serializable.Schematics;
using ProjectMER.Features.ToolGun;
using RelativePositioning;
using UnityEngine;

namespace ProjectMER.Commands.Modifying.Position.SubCommands;

/// <summary>
/// Grabs a specific <see cref="MapEditorObject"/>.
/// </summary>
public class Grab : ICommand
{
	public string Command => "grab";

	public string[] Aliases => [];

	public string Description => "Grabs an object.";

	public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
	{
		if (!sender.HasAnyPermission($"mpr.position"))
		{
			response = $"You don't have permission to execute this command. Required permission: mpr.position";
			return false;
		}

		Player? player = Player.Get(sender);
		if (player is null)
		{
			response = "This command can't be run from the server console.";
			return false;
		}

		if (!ToolGunHandler.TryGetSelectedMapObject(player, out MapEditorObject mapEditorObject))
		{
			response = "You need to select an object first!";
			return false;
		}

		if (GrabbingPlayers.Remove(player, out var previous))
		{
			Timing.KillCoroutines(previous.Handle);
			FinishGrab(previous.Object);
			response = "Ungrabbed";
			return true;
		}

		GrabbingPlayers.Add(player, (Timing.RunCoroutine(GrabbingCoroutine(player, mapEditorObject)), mapEditorObject));

		response = "Grabbed";
		return true;
	}

	private IEnumerator<float> GrabbingCoroutine(Player player, MapEditorObject mapEditorObject)
	{
		Vector3 position = player.Camera.position;
		float multiplier = Vector3.Distance(position, mapEditorObject.transform.position);
		Vector3 prevPos = position + (player.Camera.forward * multiplier);
		
		
		if (mapEditorObject.Base is SerializableSchematic _)
		{
			var players = Player.ReadyList.Where(p => !p.IsDummy && !p.IsNpc).ToList();
			foreach (var cullingZone in mapEditorObject.gameObject.GetComponentsInChildren<CullingZoneObject>())
			{
				cullingZone.Pause = true;
				foreach (var pl in players)
				{
					if (pl == null)
						continue;
					cullingZone.RemovePlayer(pl);
				}
			}
		}

		while (true)
		{
			yield return Timing.WaitForSeconds(0.1f);

			if (mapEditorObject == null || player.IsDestroyed || !ToolGunHandler.TryGetSelectedMapObject(player, out var selected) || selected != mapEditorObject)
				break;

			Vector3 newPos = mapEditorObject.transform.position = player.Camera.position + (player.Camera.forward * multiplier);

			if (prevPos == newPos)
				continue;

			prevPos = newPos;
			mapEditorObject.transform.position = prevPos;
			if (mapEditorObject.Base is SerializableTeslaGate && mapEditorObject.TryGetComponent(out TeslaGate gate))
				TeslaRooms.Place(gate);
			if (mapEditorObject.Base is SerializableDoor _)
			{
				if (mapEditorObject.TryGetComponent(out NetIdWaypoint waypointBase))
				{
					waypointBase.SetPosition();
				}
				NetworkServer.UnSpawn(mapEditorObject.gameObject);
				NetworkServer.Spawn(mapEditorObject.gameObject);
			}
			
			if (mapEditorObject.Base is SerializableGenerator _ && mapEditorObject.TryGetComponent(out SpawnableStructure structurePositionSync))
			{
				NetworkServer.UnSpawn(mapEditorObject.gameObject);
				NetworkServer.Spawn(mapEditorObject.gameObject);
			}

			if (mapEditorObject.Base is SerializableSchematic schematic)
			{
				schematic.UpdatePositionCustomObjects(mapEditorObject.gameObject, false);
			}
		}

		GrabbingPlayers.Remove(player);
		FinishGrab(mapEditorObject);
	}

	private static void FinishGrab(MapEditorObject? obj)
	{
		if (obj == null) return;
		obj.Base.Position = obj.Room.GetStoredPosition(obj.transform.position);
		try { obj.UpdateObjectAndCopies(); }
		finally
		{
			if (obj && obj.Base is SerializableSchematic)
				foreach (var zone in obj.GetComponentsInChildren<CullingZoneObject>()) zone.Pause = false;
		}
	}

	private static readonly Dictionary<Player, (CoroutineHandle Handle, MapEditorObject Object)> GrabbingPlayers = [];
}
