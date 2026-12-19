using LabApi.Features.Wrappers;
using ProjectMER.Configs;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Features.ToolGun;

public static class ToolGunHandler
{
	public static Dictionary<Player, MapEditorObject> PlayerSelectedObjectDict { get; private set; } = [];

	public static void CreateObject(Player player, ToolGunObjectType objectType, string schematicName = "")
	{
		if (!Raycast(player, out RaycastHit hit))
			return;

		if (objectType == ToolGunObjectType.Schematic)
			CreateFromShot(player, hit.point, schematicName);
		else
			CreateFor(player, hit.point, objectType, schematicName);
	}

	private static async void CreateFromShot(Player player, Vector3 position, string name)
	{
		try
		{
			var created = await CreateTracked(position, ToolGunObjectType.Schematic, name);
			if (created && Config.AutoSelect && Player.List.Contains(player))
				SelectObject(player, created);
		}
		catch (OperationCanceledException) { }
		catch (Exception ex) { Logger.Error(ex); }
	}

	public static void CreateObject(Vector3 position, ToolGunObjectType objectType, string schematicName = "")
		=> CreateFor(null, position, objectType, schematicName);

	internal static bool CreateFor(Player? player, Vector3 position, ToolGunObjectType objectType, string schematicName = "")
	{
		Room room = RoomExtensions.GetRoomAtPosition(position);

		position = room.GetStoredPosition(position);
		string roomId = room.GetRoomStringId();

		MapSchematic map = MapUtils.UntitledMap;
		string id = Guid.NewGuid().ToString("N").Substring(0, 8);

		SerializableObject serializableObject = (SerializableObject)Activator.CreateInstance(ToolGunItem.TypesDictionary[objectType]);
		serializableObject.Room = roomId;
		serializableObject.Index = room.GetRoomIndex();

		switch (serializableObject)
		{
			case SerializablePlayerSpawnpoint _:
				{
					serializableObject.Position = position + Vector3.up * 0.01f;
					break;
				}

			case SerializableTeleport _:
				{
					serializableObject.Position = position + Vector3.up;
					break;
				}

			case SerializableSchematic serializableSchematic:
				{
					serializableObject.Position = position;
					serializableSchematic.SchematicName = schematicName!;
					break;
				}

			default:
				serializableObject.Position = position;
				break;
		}

		if (!map.TryAddElement(id, serializableObject)) return false;
		int generation = map.Generation;
		try
		{
			map.SpawnObject(id, serializableObject);
			if (generation != map.Generation || !map.OwnsElement(id, serializableObject)) return false;
			var created = map.SpawnedObjects.FindLast(o => o && o.Id == id && ReferenceEquals(o.Base, serializableObject));
			if (!created) throw new InvalidOperationException($"没有生成对象 {id}");
			IndicatorObject.TrySpawnOrUpdateIndicator(created);
			if (player != null && Config.AutoSelect) SelectObject(player, created);
			return true;
		}
		catch (Exception ex)
		{
			if (generation == map.Generation && map.OwnsElement(id, serializableObject))
			{
				map.TryRemoveElement(id);
				map.DestroyObject(id);
			}
			Logger.Error(ex);
			return false;
		}
	}

	public static async Awaitable AsyncCreateObject(Vector3 position, ToolGunObjectType objectType, string schematicName = "")
	{
		await CreateTracked(position, objectType, schematicName);
	}

	internal static async Awaitable<MapEditorObject> CreateTracked(Vector3 position, ToolGunObjectType objectType, string schematicName,
		SchematicObjectDataList? prepared = null, Action<SchematicObjectDataList>? onRead = null)
	{
		Room room = RoomExtensions.GetRoomAtPosition(position);

		position = room.GetStoredPosition(position);
		string roomId = room.GetRoomStringId();

		MapSchematic map = MapUtils.UntitledMap;
		string id = Guid.NewGuid().ToString("N").Substring(0, 8);

		SerializableObject serializableObject = (SerializableObject)Activator.CreateInstance(ToolGunItem.TypesDictionary[objectType]);
		serializableObject.Room = roomId;
		serializableObject.Index = room.GetRoomIndex();

		switch (serializableObject)
		{
			case SerializablePlayerSpawnpoint _:
			{
				serializableObject.Position = position + Vector3.up * 0.01f;
				break;
			}

			case SerializableTeleport _:
			{
				serializableObject.Position = position + Vector3.up;
				break;
			}

			case SerializableSchematic serializableSchematic:
			{
				serializableObject.Position = position;
				serializableSchematic.SchematicName = schematicName!;
				serializableSchematic.PreparedData = prepared;
				serializableSchematic.OnFirstRead = onRead;
				break;
			}

			default:
				serializableObject.Position = position;
				break;
		}

		if (!map.TryAddElement(id, serializableObject))
			throw new InvalidOperationException($"无法登记对象 {id}。");
		int generation = map.Generation;
		try
		{
			await map.AsyncSpawnObject(id, serializableObject);
			if (map.Generation != generation) throw new OperationCanceledException();
			var result = map.SpawnedObjects.FirstOrDefault(o => o && o.Id == id);
			if (!result) throw new InvalidOperationException($"没有生成实例，请检查房间 {roomId} 和插件拦截记录。");
			IndicatorObject.TrySpawnOrUpdateIndicator(result);
			return result;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (generation == map.Generation && map.OwnsElement(id, serializableObject))
			{
				map.DestroyObject(id);
				map.TryRemoveElement(id);
			}
			throw;
		}
	}

	public static void DeleteObject(MapEditorObject mapEditorObject)
	{
		TryDelete(mapEditorObject);
	}

	internal static bool TryDelete(MapEditorObject obj)
	{
		if (!ToolGunEdits.Current(obj) || !obj.Map.TryRemoveElement(obj.Id)) return false;
		obj.Map.DestroyObject(obj.Id);
		return true;
	}

	public static bool TryGetMapObject(Player player, out MapEditorObject mapEditorObject)
	{
		mapEditorObject = null!;
		if (!Raycast(player, out RaycastHit hit))
			return false;

		if (!hit.transform.TryGetComponentInParent(out mapEditorObject))
			return false;

		if (mapEditorObject is IndicatorObject indicatorObject &&
		    !IndicatorObject.Dictionary.TryGetValue(indicatorObject, out mapEditorObject))
			return false;
		return mapEditorObject != null && mapEditorObject.Base != null;
	}

	public static bool TryGetSelectedMapObject(Player player, out MapEditorObject mapEditorObject)
	{
		return PlayerSelectedObjectDict.TryGetValue(player, out mapEditorObject) && mapEditorObject != null;
	}

	public static void SelectObject(Player player, MapEditorObject mapEditorObject)
	{
		ToolGunEdits.ClearGroup(player);
		if (mapEditorObject) PlayerSelectedObjectDict[player] = mapEditorObject;
		else PlayerSelectedObjectDict.Remove(player);
	}

	public static bool TryGetObjectById(string id, out MapEditorObject mapEditorObject)
		=> TryResolve(id, out mapEditorObject, out _);

	internal static bool TryResolve(string key, out MapEditorObject match, out string error)
	{
		match = null!;
		error = $"找不到对象 {key}。";
		int split = key.IndexOf(':');
		string id = split < 0 ? key : key.Substring(split + 1);
		string? name = split < 0 ? null : key.Substring(0, split);
		foreach (var map in MapUtils.LoadedMaps.Values)
		{
			if (name != null && map.Name != name) continue;
			foreach (var obj in map.SpawnedObjects)
			{
				if (!obj || obj.Id != id) continue;
				if (match && (match.MapName != obj.MapName || !ReferenceEquals(match.Base, obj.Base)))
				{
					error = $"ID {id} 重复。请指定地图名:ID，例如 {match.MapName}:{id}。";
					match = null!;
					return false;
				}
				match = obj;
			}
		}
		if (!match) return false;
		if (!ToolGunEdits.Current(match))
		{
			match = null!;
			error = "地图正在加载、ID 冲突或对象已失效，请稍后重试。";
			return false;
		}
		error = "";
		return true;
	}

	public static bool Raycast(Player player, out RaycastHit hit) => Raycast(player.Camera.position, player.Camera.forward, out hit);

	public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit) => Physics.Raycast(origin, direction, out hit, 100f, ToolGunMask.Mask);

	private static readonly CachedLayerMask ToolGunMask = new("Default", "Door", "CCTV");

	private static Config Config => ProjectMER.Singleton.Config!;
}
