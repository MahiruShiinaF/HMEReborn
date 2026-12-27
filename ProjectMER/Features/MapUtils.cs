using System.Threading;
using System.Threading.Tasks;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using PlayerRoles;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.Serializable.Lockers;
using ProjectMER.Features.Serializable.Schematics;
using ProjectMER.Features.ToolGun;
using UnityEngine;
using Utf8Json;
using YamlDotNet.Core;
using CameraType = ProjectMER.Features.Enums.CameraType;

namespace ProjectMER.Features;

public static class MapUtils
{
	public const string UntitledMapName = "Untitled";

	public static MapSchematic UntitledMap => LoadedMaps.GetOrAdd(UntitledMapName, () => new(UntitledMapName));

	public static Dictionary<string, MapSchematic> LoadedMaps { get; private set; } = [];

	public static void SaveMap(string mapName)
	{
		if (mapName == UntitledMapName)
			throw new InvalidOperationException("This map name is reserved for internal use!");
		
		// Older maps split gates out of the blueprint by display name. Preserve
		// object IDs, model selection and children on all newly saved schematics.
		foreach (var entry in UntitledMap.Schematics.Values) entry.KeepEmbeddedTeslaGates = true;
		foreach (var mapObject in UntitledMap.SpawnedObjects.ToArray())
		{
			if (!ProjectMER.Singleton.Config!.BackwardСompatibility) break;
			
			if (mapObject.Base is not SerializableSchematic schematic) continue;
			if (!TryGetSchematicDataByName(schematic.FolderPath ?? ProjectMER.SchematicsDir, schematic.SchematicName, out var data)) continue;
			foreach (var block in data.Blocks.ToArray())
			{
				if (block.BlockType is not BlockType.Teleport
				    and not BlockType.Door
				    and not BlockType.Locker
				    and not BlockType.Workstation
				    and not BlockType.Camera
				    and not BlockType.ShootingTarget
				    and not BlockType.PlayerSpawnPoint
				    and not BlockType.Capybara)
					continue;
				if (!mapObject.GetComponent<SchematicObject>().ObjectFromId.TryGetValue(block.ObjectId, out var transform) ||
				    !transform) continue;
				Room room = RoomExtensions.GetRoomAtPosition(transform.position);

				var position = room.GetStoredPosition(transform.position);
				string roomId = room.GetRoomStringId();

				ToolGunObjectType type = block.BlockType switch
				{
					BlockType.Teleport => ToolGunObjectType.Teleport,
					BlockType.Door => ToolGunObjectType.Door,
					BlockType.Locker => ToolGunObjectType.Locker,
					BlockType.Workstation => ToolGunObjectType.Workstation,
					BlockType.Camera => ToolGunObjectType.Scp079Camera,
					BlockType.ShootingTarget => ToolGunObjectType.ShootingTarget,
					BlockType.PlayerSpawnPoint => ToolGunObjectType.PlayerSpawnpoint,
					BlockType.Capybara => ToolGunObjectType.Capybara,
					_ => throw new ArgumentOutOfRangeException()
				};

				SerializableObject serializableObject =
					(SerializableObject)Activator.CreateInstance(ToolGunItem.TypesDictionary[type]);
				serializableObject.Room = roomId;
				serializableObject.Index = room.GetRoomIndex();
				serializableObject.Position = position;
				serializableObject.Scale = block.Scale == Vector3.zero ? Vector3.one : block.Scale;
				var rotation = transform.rotation;
				if (block.UseModelPose && PrefabManager.TryGetModelPose(transform, out var pose))
				{
					rotation *= Quaternion.Inverse(pose.Rotation);
					serializableObject.Scale = pose.AuthoredScale(transform.lossyScale);
				}
				serializableObject.Rotation = (room.Name == RoomName.SzExterior ? rotation :
					Quaternion.Inverse(room.Transform.rotation) * rotation).eulerAngles;

				var id = block.Name;
				
				switch (serializableObject)
				{
					case SerializableTeleport serializableTeleport:
					{
						if (block.Properties.TryGetValue("Targets", out var targetsObj))
						{
							foreach (var target in (List<object>)targetsObj)
							{
								serializableTeleport.Targets.Add(Convert.ToString(target));
							}
						}
						if (block.Properties.TryGetValue("Cooldown", out var cooldown))
							serializableTeleport.Cooldown = Convert.ToSingle(cooldown);
						break;
					}
					case SerializableDoor serializableDoor:
						serializableDoor.DoorType = (DoorType)Convert.ToInt32(block.Properties["DoorType"]);
						serializableDoor.IsOpen = Convert.ToBoolean(block.Properties["IsOpen"]);
						serializableDoor.IsLocked = Convert.ToBoolean(block.Properties["IsLocked"]);
						serializableDoor.RequiredPermissions =
							(DoorPermissionFlags)Convert.ToUInt16(block.Properties["RequiredPermissions"]);
						serializableDoor.RequireAll = Convert.ToBoolean(block.Properties["RequireAll"]);
						break;
					case SerializableWorkstation serializableWorkstation:
						serializableWorkstation.IsInteractable = Convert.ToBoolean(block.Properties["IsInteractable"]);
						break;
					case SerializableLocker serializableLocker:
						List<SerializableLockerChamber> convertedChambers = new(((List<object>)block.Properties["Chambers"]).Count);
						foreach (var json in (List<object>)block.Properties["Chambers"])
						{
							var chamber = Convert.ToString(json);
							convertedChambers.Add(JsonSerializer.Deserialize<SerializableLockerChamber>(chamber));
						}
		
						List<SerializableLockerLoot> convertedLoot = new(((List<object>)block.Properties["Loot"]).Count);
						foreach (var json in (List<object>)block.Properties["Loot"])
						{
							var loot = Convert.ToString(json);
							convertedLoot.Add(JsonSerializer.Deserialize<SerializableLockerLoot>(loot));
						}
						serializableLocker.Loot = convertedLoot;
						serializableLocker.Chambers = convertedChambers;
						serializableLocker.LockerType = (LockerType)Convert.ToInt32(block.Properties["LockerType"]);
						break;
					case SerializableScp079Camera serializableScp079Camera:
						serializableScp079Camera.CameraType = (CameraType)Convert.ToInt32(block.Properties["CameraType"]);
						serializableScp079Camera.Label = Convert.ToString(block.Properties["Label"]);
						break;
					case SerializableShootingTarget serializableShootingTarget:
						serializableShootingTarget.TargetType = (TargetType)Convert.ToInt32(block.Properties["TargetType"]);
						break;
					case SerializablePlayerSpawnpoint serializablePlayerSpawnpoint:
						foreach (var role in (List<object>)block.Properties["Roles"])
						{
							serializablePlayerSpawnpoint.Roles.Add((RoleTypeId)Convert.ToSByte(role));
						}
						break;
				}

				if (UntitledMap.TryAddElement(id, serializableObject))
					UntitledMap.SpawnObject(id, serializableObject);
				
				foreach (MapEditorObject mapEditorObject in UntitledMap.SpawnedObjects.ToArray())
				{
					if (mapEditorObject.Id != id)
						continue;

					IndicatorObject.TrySpawnOrUpdateIndicator(mapEditorObject);
				}
			}
		}

		if (LoadedMaps.TryGetValue(mapName, out MapSchematic map)) // Map is already loaded
		{
			map.Merge(UntitledMap);
		}
		else if (TryGetMapData(mapName, out map)) // Map isn't loaded but map file exists
		{
			map.Merge(UntitledMap);
		}
		else // Map isn't loaded and map file doesn't exist
		{
			map = new MapSchematic(mapName).Merge(UntitledMap);
		}

		string path = Path.Combine(ProjectMER.MapsDir, $"{mapName}.yml");
		File.WriteAllText(path, YamlParser.Serializer.Serialize(map));
		map.IsDirty = false;

		// Register the saved map now. Unloading even before the first frame must cancel it.
		MapSchematic saved = GetMapData(mapName);
		UnloadMap(UntitledMapName);
		ReplaceMap(saved, defer: true);
	}

	public static void LoadMap(string mapName)
	{
		// Parse first so a broken edit cannot remove the working map.
		ReplaceMap(GetMapData(mapName), defer: false);
	}

	private static void ReplaceMap(MapSchematic map, bool defer)
	{
		if (LoadedMaps.TryGetValue(map.Name, out var previous)) map.RetainVisuals(previous);
		bool replacing = UnloadMap(map.Name);
		LoadedMaps.Add(map.Name, map);
		map.Reload(defer || replacing);
	}

	public static bool UnloadMap(string mapName)
	{
		if (!LoadedMaps.TryGetValue(mapName, out var map)) return false;
		LoadedMaps.Remove(mapName);
		map.Unload();
		return true;
	}

	internal static void UnloadAll()
	{
		var maps = LoadedMaps.Values.ToArray();
		LoadedMaps.Clear();
		foreach (var map in maps) map.Unload();
	}

	public static bool TryGetMapData(string mapName, out MapSchematic mapSchematic)
	{
		try
		{
			mapSchematic = GetMapData(mapName);
			return true;
		}
		catch (Exception)
		{
			mapSchematic = null!;
			return false;
		}
	}

	public static MapSchematic GetMapData(string mapName)
	{
		MapSchematic map;

		string path = Path.Combine(ProjectMER.MapsDir, $"{mapName}.yml");
		if (!File.Exists(path))
		{
			string error = $"Failed to load map data: File {mapName}.yml does not exist!";
			throw new FileNotFoundException(error);
		}

		try
		{
			DateTime modified = File.GetLastWriteTimeUtc(path);
			map = YamlParser.Deserializer.Deserialize<MapSchematic>(File.ReadAllText(path));
			map.Name = mapName;
			map.FileModifiedUtc = modified;
		}
		catch (YamlException e)
		{
			string error = $"Failed to load map data: File {mapName}.yml has YAML errors!\n{e.ToString().Split('\n')[0]}";
			throw new YamlException(error);
		}

		return map;
	}

	public static bool TryGetSchematicDataByName(string schematicName, out SchematicObjectDataList data)
		=> TryGetSchematicDataByName(ProjectMER.SchematicsDir, schematicName, out data);

	public static bool TryGetSchematicDataByName(string folderPath, string schematicName, out SchematicObjectDataList data)
	{
		try
		{
			data = GetSchematicDataByName(folderPath, schematicName);
			return true;
		}
		catch (Exception)
		{
			data = null!;
			return false;
		}
	}

	public static SchematicObjectDataList GetSchematicDataByName(string schematicName)
		=> GetSchematicDataByName(ProjectMER.SchematicsDir, schematicName);

	public static SchematicObjectDataList GetSchematicDataByName(string folderPath, string schematicName)
		=> ReadSchematic(ResolveSchematic(folderPath, schematicName));

	// Resolve both layouts without creating directories or moving source assets.
	internal static FileInfo ResolveSchematic(string folder, string name)
	{
		string dir = Path.Combine(folder, name);
		string path = Path.Combine(dir, name + ".json");
		if (!File.Exists(path) && File.Exists(dir + ".json")) path = dir + ".json";

		var file = new FileInfo(path);
		if (file.Exists) return file;
		bool missingDir = !Directory.Exists(dir);
		string error = $"Failed to load schematic data: {(missingDir ? "Directory " + name : "File " + name + ".json")} does not exist in {folder}!";
		Logger.Error(error);
		if (missingDir) throw new DirectoryNotFoundException(error);
		throw new FileNotFoundException(error);
	}

	private static SchematicObjectDataList DecodeSchematic(FileInfo file)
	{
		var data = Performance.SchematicCache.Decode(file);
		// Keep the legacy logical directory for model identity and optional sidecars.
		string name = Path.GetFileNameWithoutExtension(file.Name);
		data.Path = string.Equals(file.Directory!.Name, name, StringComparison.OrdinalIgnoreCase)
			? file.DirectoryName! : Path.Combine(file.DirectoryName!, name);
		return data;
	}

	internal static SchematicObjectDataList ReadSchematic(FileInfo file)
	{
		try { return DecodeSchematic(file); }
		catch (JsonParsingException e)
		{
			string error = $"Failed to load schematic data: File {file.Name} has JSON errors!\n{e.Message.Split('\n')[0]}";
			Logger.Error(error);
			throw new JsonParsingException(error);
		}
	}

	internal const int AsyncReadThreshold = 32 * 1024;
	private static readonly SemaphoreSlim Readers = new(2, 2);

	// Only DTO decoding runs on workers. Resume from Unity's frame loop even when
	// the caller has no SynchronizationContext. Observe failures even after unload.
	internal static async Awaitable<SchematicObjectDataList?> LoadSchematicAsync(string? folder, string name, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		try
		{
			var file = ResolveSchematic(folder ?? ProjectMER.SchematicsDir, name);
			if (file.Length < AsyncReadThreshold)
			{
				if (!SpawnFrameScheduler.TryReserve())
					await SpawnFrameScheduler.WaitForBudgetAsync(token);
				return ReadSchematic(file);
			}

			var read = Task.Run(async () =>
			{
				try
				{
					await Readers.WaitAsync(token).ConfigureAwait(false);
					try
					{
						token.ThrowIfCancellationRequested();
						return (data: DecodeSchematic(file), error: (Exception?)null);
					}
					finally { Readers.Release(); }
				}
				catch (Exception ex) { return (data: (SchematicObjectDataList?)null, error: ex); }
			});
			do { await Awaitable.NextFrameAsync(token); } while (!read.IsCompleted);
			token.ThrowIfCancellationRequested();
			var result = read.GetAwaiter().GetResult();
			if (result.error != null) throw result.error;
			return result.data;
		}
		catch (OperationCanceledException) { throw; }
		catch (Exception ex)
		{
			Logger.Error($"Cannot load schematic '{name}': {ex.Message}");
			return null;
		}
	}

	public static string[] GetAvailableSchematicNames() => GetAvailableSchematicNames(ProjectMER.SchematicsDir);
	public static string[] GetAvailableSchematicNames(string folder) => Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Select(Path.GetFileNameWithoutExtension).Where(x => !x.Contains('-')).ToArray();

	public static string GetColoredMapName(string mapName)
	{
		if (mapName == UntitledMapName)
			return $"<color=grey><b><i>{UntitledMapName}</i></b></color>";

		bool isDirty = false;
		if (LoadedMaps.TryGetValue(mapName, out MapSchematic mapSchematic))
			isDirty = mapSchematic.IsDirty;

		return isDirty ? $"<i>{GetColoredString(mapName)}</i>" : GetColoredString(mapName);
	}

	public static string GetColoredString(string s)
	{
		uint value = Math.Min(((uint)s.GetHashCode()) / 255, 16777215);
		string colorHex = value.ToString("X6");
		return $"<color=#{colorHex}><b>{s}</b></color>";
	}
}
