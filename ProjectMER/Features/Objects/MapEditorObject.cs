using LabApi.Features.Wrappers;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.ToolGun;
using UnityEngine;

namespace ProjectMER.Features.Objects;

public class MapEditorObject : MonoBehaviour
{
	public SerializableObject Base;

	public string MapName { get; protected set; }

	public string Id { get; protected set; }

	public Room Room { get; protected set; }

	public MapSchematic Map => MapUtils.LoadedMaps[MapName];

	public MapEditorObject Init(SerializableObject serializableObject, string mapName, string id, Room room)
	{
		Base = serializableObject;
		MapName = mapName;
		Id = id;
		Room = room;

		return this;
	}

	public virtual void UpdateObjectAndCopies()
	{
		if (!this || MapName == null || !MapUtils.LoadedMaps.TryGetValue(MapName, out var map) ||
		    !map.SpawnedObjects.Contains(this)) return;

		map.IsDirty = true;
		if (Base.RequiresReloading)
		{
			Base._prevIndex = Base.Index;
			Respawn(map, Id, Base, IndicatorObject.TryGetIndicator(this, out _));
			return;
		}

		foreach (var copy in map.SpawnedObjects.ToArray())
		{
			if (copy != null && copy.Id == Id && ReferenceEquals(copy.Base, Base) && copy.Room.Base != null)
				copy.UpdateCopy();
		}
	}

	private static async void Respawn(MapSchematic map, string id, SerializableObject data, bool restoreIndicator)
	{
		try
		{
			int generation = map.Generation;
			var selections = ToolGunHandler.PlayerSelectedObjectDict;
			var previous = selections.Where(pair => pair.Value != null && pair.Value.MapName == map.Name &&
				pair.Value.Id == id && ReferenceEquals(pair.Value.Base, data))
				.Select(pair => (pair.Key, pair.Value, pair.Value.Room)).ToArray();
			await map.RespawnAsync(id, data, restoreIndicator);
			if (generation != map.Generation || !MapUtils.LoadedMaps.TryGetValue(map.Name, out var current) ||
			    !ReferenceEquals(current, map)) return;

			foreach (var pair in previous)
			{
				// Unity's destroyed instances compare equal to null. Only restore an unchanged selection.
				if (pair.Key.IsDestroyed || !selections.TryGetValue(pair.Key, out var selected) ||
				    !ReferenceEquals(selected, pair.Value)) continue;
				var replacement = map.SpawnedObjects.Find(obj => obj != null && obj.Id == id &&
					ReferenceEquals(obj.Base, data) && ReferenceEquals(obj.Room, pair.Room))
					?? map.SpawnedObjects.Find(obj => obj != null && obj.Id == id && ReferenceEquals(obj.Base, data));
				if (replacement != null) ToolGunHandler.SelectObject(pair.Key, replacement);
				else selections.Remove(pair.Key);
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex) { Logger.Error($"Map {map.Name}, object {id} failed to respawn: {ex}"); }
	}

	private void UpdateCopy()
	{
		IndicatorObject.TrySpawnOrUpdateIndicator(this);
		Base.SpawnOrUpdateObject(Room, gameObject);
	}

	/// <summary>
	/// Destroys the object.
	/// </summary>
	public void Destroy()
	{
		try { IndicatorObject.TryDestroyIndicator(this); }
		finally
		{
			try { if (TryGetComponent<SchematicObject>(out var root)) root.Recycle(); }
			finally { Destroy(gameObject); }
		}
	}
}
