using AdminToys;
using LabApi.Features.Wrappers;
using MapGeneration.Distributors;
using Mirror;
using ProjectMER.Events.Handlers;
using ProjectMER.Features.Enums;
using ProjectMER.Events.Arguments;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Interfaces;
using ProjectMER.Features.Objects;
using RelativePositioning;
using UnityEngine;
using PrimitiveObjectToy = AdminToys.PrimitiveObjectToy;
using SpawnableCullingParent = AdminToys.SpawnableCullingParent;

namespace ProjectMER.Features.Serializable.Schematics;

public class SerializableSchematic : SerializableObject, IIndicatorDefinition
{
	// When provided, this folder will be used instead of the default ProjectMER.SchematicsDir
	public string? FolderPath { get; init; }
	public string SchematicName { get; set; } = "None";
	public bool KeepEmbeddedTeslaGates { get; set; }

	// One-shot command preflight. Never cache mutable block data across rooms or reloads.
	internal SchematicObjectDataList? PreparedData;
	internal Action<SchematicObjectDataList>? OnFirstRead;

	public override GameObject? SpawnOrUpdateObject(Room? room = null, GameObject? instance = null)
	{
		PrimitiveObjectToy schematic = instance == null ? UnityEngine.Object.Instantiate(PrefabManager.PrimitiveObject) : instance.GetComponent<PrimitiveObjectToy>();
		schematic.NetworkPrimitiveFlags = PrimitiveFlags.None;
		schematic.NetworkMovementSmoothing = 60;

		Vector3 position = room.GetAbsolutePosition(Position);
		Quaternion rotation = room.GetAbsoluteRotation(Rotation);
		_prevIndex = Index;

		schematic.name = $"CustomSchematic-{SchematicName}";
		schematic.transform.SetPositionAndRotation(position, rotation);
		schematic.transform.localScale = Scale;

		FlickerController.OnSchematicUpdate(schematic.gameObject);
		UpdatePositionCustomObjects(schematic);
		
		if (instance == null)
		{
			SchematicObjectDataList data;
			bool success;
			if (FolderPath != null)
			{
				success = MapUtils.TryGetSchematicDataByName(FolderPath, SchematicName, out data);
			}
			else
			{
				success = MapUtils.TryGetSchematicDataByName(SchematicName, out data);
			}

			if (!success)
			{
				GameObject.Destroy(schematic.gameObject);
				return null;
			}

			SchematicSpawningEventArgs ev = new(data, SchematicName);
			Schematic.OnSchematicSpawning(ev);
			data = ev.Data;

			if (!ev.IsAllowed)
			{
				GameObject.Destroy(schematic.gameObject);
				return null;
			}
			
			NetworkServer.Spawn(schematic.gameObject);
			try { schematic.gameObject.AddComponent<SchematicObject>().Init(data); }
			catch
			{
				NetworkServer.Destroy(schematic.gameObject);
				throw;
			}
		}

		return schematic.gameObject;
	}

	public override Awaitable<GameObject?> AsyncSpawnOrUpdateObject(Room? room = null, GameObject? instance = null)
		=> SpawnAsync(room, instance, default);

	internal Awaitable<GameObject?> AsyncSpawnForMap(Room room, System.Threading.CancellationToken token, MapSchematic? map = null)
		=> SpawnAsync(room, null, token, map);

	private async Awaitable<GameObject?> SpawnAsync(Room? room, GameObject? instance, System.Threading.CancellationToken token, MapSchematic? map = null)
	{
		token.ThrowIfCancellationRequested();
		bool owned = instance == null;
		SchematicObjectDataList? loaded = null;
		if (owned)
		{
			var prepared = PreparedData;
			var check = OnFirstRead;
			PreparedData = null;
			OnFirstRead = null;
			loaded = prepared ?? await MapUtils.LoadSchematicAsync(FolderPath, SchematicName, token);
			token.ThrowIfCancellationRequested();
			if (loaded == null) return null;
			if (!SpawnFrameScheduler.TryReserve())
				await SpawnFrameScheduler.WaitForBudgetAsync(token);
			check?.Invoke(loaded);
		}
		using var slot = owned && map != null && ProjectMER.Singleton.Config!.AutoOptimization
			? await Performance.ModelSchedule.Enter(SchematicName, loaded!.Blocks.Count, token) : null;
		token.ThrowIfCancellationRequested();
		var schematic = owned ? UnityEngine.Object.Instantiate(PrefabManager.PrimitiveObject) : instance!.GetComponent<PrimitiveObjectToy>();
		void Discard()
		{
			if (!owned || !schematic) return;
			owned = false;
			if (schematic.netId != 0 && NetworkServer.spawned.ContainsKey(schematic.netId))
				NetworkServer.Destroy(schematic.gameObject);
			else GameObject.Destroy(schematic.gameObject);
		}
		using var registration = token.CanBeCanceled ? token.Register(Discard) : default;
		try
		{
			schematic.NetworkPrimitiveFlags = PrimitiveFlags.None;
			schematic.NetworkMovementSmoothing = 60;
	
			Vector3 position = room.GetAbsolutePosition(Position);
			Quaternion rotation = room.GetAbsoluteRotation(Rotation);
			_prevIndex = Index;
	
			schematic.name = $"CustomSchematic-{SchematicName}";
			schematic.transform.SetPositionAndRotation(position, rotation);
			schematic.transform.localScale = Scale;
	
			FlickerController.OnSchematicUpdate(schematic.gameObject);
			UpdatePositionCustomObjects(schematic);
			
			if (owned)
			{
				SchematicSpawningEventArgs ev = new(loaded!, SchematicName);
				Schematic.OnSchematicSpawning(ev);
				var data = ev.Data;
	
				if (!ev.IsAllowed)
				{
					Discard();
					return null;
				}
				
				token.ThrowIfCancellationRequested();
				// Recheck after the root setup and plugin events. Native lifts always
				// get a fresh frame because first-use setup can exceed the entire budget.
				if (data.Blocks.Exists(b => b.BlockType == Enums.BlockType.NativeLift) || !SpawnFrameScheduler.TryReserve())
				{
					await SpawnFrameScheduler.WaitForBudgetAsync(token);
					token.ThrowIfCancellationRequested();
					if (!schematic) return null;
				}
				NetworkServer.Spawn(schematic.gameObject);
				var root = schematic.gameObject.AddComponent<SchematicObject>();
				root.LoadingMap = map;
				root.AllowAutoVisuals = map != null && !ev.PreserveTransforms;
				root.KeepEmbeddedTeslaGates = KeepEmbeddedTeslaGates;
				try { await root.AsyncInit(data); }
				finally { root.LoadingMap = null; }
			}
			token.ThrowIfCancellationRequested();
			return schematic ? schematic.gameObject : null;
		}
		catch
		{
			Discard();
			token.ThrowIfCancellationRequested();
			throw;
		}
	}

	public void UpdatePositionCustomObjects(GameObject instance, bool updateDoors = true)
	{
		if (!instance || !instance.TryGetComponent(out SchematicObject root)) return;
		var zones = updateDoors ? instance.GetComponentsInChildren<CullingZoneObject>() : Array.Empty<CullingZoneObject>();
		try
		{
			foreach (var zone in zones)
			{
				if (zone.Pause) continue;
				zone.Pause = true;
				foreach (var player in Player.ReadyList)
					if (player != null && !player.IsDummy && !player.IsNpc) zone.RemovePlayer(player);
			}

			foreach (var schematic in root.MovementTree())
			{
				schematic.MoveElevators();
				foreach (var block in schematic.MovementBlocks)
				{
					if (!schematic.ObjectFromId.TryGetValue(block.ObjectId, out var obj) || !obj ||
					    !schematic.ObjectFromId.TryGetValue(block.ParentId, out var parent) || !parent) continue;
					if (block.BlockType is BlockType.Door or BlockType.MirrorPrefab or BlockType.CullingParent
					    or BlockType.NativePrefab or BlockType.TeslaGate)
					{
						block.Place(obj, schematic.ChildSpace(block.ParentId, parent));
					}
					if (!updateDoors) continue;
					// Admin toys synchronize movement themselves. UnSpawn/Spawn on a live
					// WaypointToy registers a second waypoint which outlives its transform.
					if (obj.TryGetComponent(out AdminToys.WaypointToy _)) continue;
					if (obj.TryGetComponent(out SpawnableCullingParent culling))
					{
						culling.NetworkBoundsPosition = obj.position;
						if (!block.Properties.ContainsKey("BoundsSize")) culling.NetworkBoundsSize = obj.localScale;
						continue;
					}
					if (obj.TryGetComponent(out NetIdWaypoint waypoint)) waypoint.SetPosition();
					if (!obj.TryGetComponent(out NetworkIdentity identity) || identity.netId == 0 ||
					    !NetworkServer.spawned.TryGetValue(identity.netId, out var active) || active != identity) continue;
					if (block.CacheConnectorPose && schematic.PipeUnchanged(block.ObjectId, identity)) continue;
					NetworkServer.UnSpawn(obj.gameObject);
					NetworkServer.Spawn(obj.gameObject);
					if (block.CacheConnectorPose) schematic.RecordPipe(block.ObjectId, identity);
				}
			}
		}
		finally
		{
			foreach (var zone in zones)
			{
				if (!zone) continue;
				try { zone.RefreshNetIds(); }
				catch (Exception ex) { Logger.Warn($"Culling refresh failed: {ex.Message}"); }
				finally { zone.Pause = false; }
			}
		}
	}

	public void UpdatePositionCustomObjects(PrimitiveObjectToy instance) => UpdatePositionCustomObjects(instance.gameObject);
	
	// This is necessary so that the schematic can be removed using a toolgun.
	public GameObject SpawnOrUpdateIndicator(Room room, GameObject? instance = null)
	{
		PrimitiveObjectToy root;
		Vector3 position = room.GetAbsolutePosition(Position);
		Quaternion rotation = room.GetAbsoluteRotation(Rotation);

		if (instance == null)
		{
			root = UnityEngine.Object.Instantiate(PrefabManager.PrimitiveObject);
			root.NetworkPrimitiveFlags = PrimitiveFlags.Visible;
			root.NetworkMaterialColor = new Color(2, 0, 0, 0.9f);
			root.NetworkPrimitiveType = PrimitiveToyType.Cube;
		}
		else
		{
			root = instance.GetComponent<PrimitiveObjectToy>();
		}
		
		root.transform.position = position;
		root.transform.rotation = rotation;
		root.transform.localScale = Scale;

		return root.gameObject;
	}
}
