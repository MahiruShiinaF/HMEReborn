using LabApi.Features.Wrappers;
using NorthwoodLib.Pools;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable.Lockers;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;
using System.Threading;

namespace ProjectMER.Features.Serializable;

public class MapSchematic
{
	public MapSchematic() { }

	public MapSchematic(string mapName)
	{
		Name = mapName;
	}

	public string Name;

	public bool IsDirty;

	public Dictionary<string, SerializablePrimitive> Primitives { get; set; } = [];

	public Dictionary<string, SerializableLight> Lights { get; set; } = [];

	public Dictionary<string, SerializableDoor> Doors { get; set; } = [];

	public Dictionary<string, SerializableWorkstation> Workstations { get; set; } = [];

	public Dictionary<string, SerializableItemSpawnpoint> ItemSpawnpoints { get; set; } = [];

	public Dictionary<string, SerializablePlayerSpawnpoint> PlayerSpawnpoints { get; set; } = [];

	public Dictionary<string, SerializableCapybara> Capybaras { get; set; } = [];

	public Dictionary<string, SerializableText> Texts { get; set; } = [];

	public Dictionary<string, SerializableInteractable> Interactables { get; set; } = [];

	public Dictionary<string, SerializableScp079Camera> Scp079Cameras { get; set; } = [];

	public Dictionary<string, SerializableShootingTarget> ShootingTargets { get; set; } = [];

	public Dictionary<string, SerializableSchematic> Schematics { get; set; } = [];

	public Dictionary<string, SerializableTeleport> Teleports { get; set; } = [];

	public Dictionary<string, SerializableTeslaGate> TeslaGates { get; set; } = [];

	public Dictionary<string, SerializableLocker> Lockers { get; set; } = [];

	public Dictionary<string, SerializableWaypoint> Waypoints { get; set; } = [];
	
	public Dictionary<string, SerializablePlayerBlocker> PlayerBlockers { get; set; } = [];
	
	public Dictionary<string, SerializableGenerator> Generators { get; set; } = [];

	public List<MapEditorObject> SpawnedObjects = [];

	public MapSchematic Merge(MapSchematic other)
	{
		Primitives.AddRange(other.Primitives);
		Lights.AddRange(other.Lights);
		Doors.AddRange(other.Doors);
		Workstations.AddRange(other.Workstations);
		ItemSpawnpoints.AddRange(other.ItemSpawnpoints);
		PlayerSpawnpoints.AddRange(other.PlayerSpawnpoints);
		Capybaras.AddRange(other.Capybaras);
		Texts.AddRange(other.Texts);
		Interactables.AddRange(other.Interactables);
		Scp079Cameras.AddRange(other.Scp079Cameras);
		ShootingTargets.AddRange(other.ShootingTargets);
		Teleports.AddRange(other.Teleports);
		TeslaGates.AddRange(other.TeslaGates);
		Lockers.AddRange(other.Lockers);
		Waypoints.AddRange(other.Waypoints);
		PlayerBlockers.AddRange(other.PlayerBlockers);
		Generators.AddRange(other.Generators);
		Schematics.AddRange(other.Schematics);

		return this;
	}

	// Runtime state belongs to one map instance. No dictionary enumerator survives a frame.
	private readonly Dictionary<string, CancellationTokenSource> _active = [];
	private HashSet<string>? _skipped;
	private HashSet<string>? _loadedIds;
	private bool _unloaded;
	internal DateTime FileModifiedUtc { get; set; }
	internal int Generation { get; private set; }
	internal bool IsLoading => _skipped != null;
	internal bool HasLoadedObject(string id) => _loadedIds?.Contains(id) ??
		SpawnedObjects.Exists(obj => obj != null && obj.Id == id);

	private HashSet<MapEditorObject>? _matchedLegacyGates;
	internal bool MatchLegacyGate(string name, Vector3 position)
	{
		if (!TeslaGates.TryGetValue(name, out var gate) || !HasLoadedObject(name)) return false;
		// A single old standalone entry replaces at most one block, even when
		// several schematics or several blocks share the same display name.
		foreach (var obj in SpawnedObjects)
			if (obj && obj.Id == name && ReferenceEquals(obj.Base, gate) &&
			    (obj.transform.position - position).sqrMagnitude < 0.0001f &&
			    (_matchedLegacyGates ??= []).Add(obj)) return true;
		return false;
	}

	private readonly Dictionary<string, MapEditorObject> _retained = [];

	// Only transfer one unambiguous, unchanged placement. Other objects keep the
	// original teardown, plugin events, room expansion and interaction lifecycle.
	internal void RetainVisuals(MapSchematic previous)
	{
		if (previous.IsLoading || previous._active.Count != 0 || _retained.Count != 0 ||
		    Events.Handlers.Schematic.HasLifetimeHooks || ProjectMER.Singleton.Config?.AutoOptimization != true) return;
		var candidates = new Dictionary<string, MapEditorObject?>();
		foreach (var obj in previous.SpawnedObjects)
		{
			if (!obj) continue;
			if (!candidates.TryAdd(obj.Id, obj)) candidates[obj.Id] = null;
		}
		foreach (var pair in candidates)
		{
			var obj = pair.Value;
			if (!obj || obj!.Base is not SerializableSchematic old || !Schematics.TryGetValue(pair.Key, out var next) ||
			    obj.Room.Base == null || old.Room != next.Room || old.Index != next.Index || old.SchematicName != next.SchematicName ||
			    old.FolderPath != next.FolderPath || next.PreparedData != null || next.OnFirstRead != null ||
			    !obj.transform.position.Equals(obj.Room.GetAbsolutePosition(next.Position)) ||
			    !obj.transform.rotation.Equals(obj.Room.GetAbsoluteRotation(next.Rotation)) ||
			    !obj.transform.localScale.Equals(next.Scale) ||
			    !obj.TryGetComponent<SchematicObject>(out var root) || !root.CanPatch) continue;
			_retained.Add(pair.Key, obj);
		}
		if (_retained.Count > 0)
			previous.SpawnedObjects.RemoveAll(obj => obj && _retained.TryGetValue(obj.Id, out var retained) && retained == obj);
	}

	public void Reload() => Reload(SpawnedObjects.Count > 0);

	internal void Reload(bool defer)
	{
		if (_unloaded) return;
		if (MapUtils.LoadedMaps.TryGetValue(Name, out var current))
		{
			if (!ReferenceEquals(this, current)) return;
		}
		else MapUtils.LoadedMaps.Add(Name, this);

		if (!IsLoading) RetainVisuals(this);
		var retained = new Dictionary<string, MapEditorObject>(_retained);
		_retained.Clear();
		StopGeneration();
		if (_unloaded)
		{
			foreach (var obj in retained.Values) DestroyInstance(obj);
			return;
		}
		foreach (var pair in retained)
		{
			_retained.Add(pair.Key, pair.Value);
			SpawnedObjects.Add(pair.Value);
		}
		_skipped = [];
		bool legacy = ProjectMER.Singleton.Config!.BackwardСompatibility;
		if (legacy) _loadedIds = [];
		LoadAsync(Generation, legacy, defer);
	}

	private async void LoadAsync(int generation, bool legacy, bool defer)
	{
		// One token is enough for the serial queue. Rotate it only when an individual entry is cancelled.
		CancellationTokenSource batch = new();
		try
		{
			List<(string Id, SerializableObject Data, System.Collections.IDictionary Source)> work = [];
			void Add<T>(Dictionary<string, T> items) where T : SerializableObject
			{
				foreach (var pair in items) work.Add((pair.Key, pair.Value, items));
			}

			Add(Primitives);
			Add(Lights);
			Add(Doors);
			Add(Workstations);
			Add(ItemSpawnpoints);
			Add(PlayerSpawnpoints);
			Add(Capybaras);
			Add(Texts);
			Add(Interactables);
			if (!legacy) Add(Schematics);
			Add(Scp079Cameras);
			Add(ShootingTargets);
			Add(Teleports);
			Add(TeslaGates);
			Add(Lockers);
			Add(Waypoints);
			Add(PlayerBlockers);
			Add(Generators);
			if (legacy) Add(Schematics);

			// Unity destroys the previous roots at the end of the frame.
			if (defer) await Awaitable.NextFrameAsync();
			foreach (var (id, data, source) in work)
			{
				if (generation != Generation) return;
				if (_skipped!.Contains(id) || !ReferenceEquals(source[id], data)) continue;
				try
				{
					if (data is SerializableSchematic model && _retained.Remove(id, out var existing) && existing)
					{
						_active.Add(id, batch);
						try
						{
							var token = batch.Token;
							var input = await MapUtils.LoadSchematicAsync(model.FolderPath, model.SchematicName, token);
							token.ThrowIfCancellationRequested();
							if (generation != Generation || !existing || !ReferenceEquals(source[id], model)) continue;
							if (input == null || (!Events.Handlers.Schematic.HasLifetimeHooks &&
							    await existing.GetComponent<SchematicObject>().Patch(input, token)))
							{
								existing.Base = model;
								model._prevIndex = model.Index;
								_loadedIds?.Add(id);
								continue;
							}
							SpawnedObjects.Remove(existing);
							DestroyInstance(existing);
						}
						finally
						{
							if (_active.TryGetValue(id, out var owner) && owner == batch) _active.Remove(id);
						}
					}
					await SpawnAsync(id, data, source, batch);
				}
				catch (OperationCanceledException) when (batch.IsCancellationRequested)
				{
					if (generation != Generation) return;
					batch.Dispose();
					batch = new();
				}
				catch (Exception ex)
				{
					Logger.Error($"Map {Name}, object {id} failed to load: {ex}");
				}
			}
		}
		catch (Exception ex)
		{
			Logger.Error($"Map {Name} failed to load: {ex}");
		}
		finally
		{
			batch.Dispose();
			if (generation == Generation)
			{
				_retained.Clear();
				_skipped = null;
				_loadedIds = null;
				_matchedLegacyGates = null;
			}
		}
	}

	internal void Unload()
	{
		_unloaded = true;
		StopGeneration();
	}

	private void StopGeneration()
	{
		Generation++;
		_retained.Clear();
		_matchedLegacyGates = null;
		_skipped = null;
		_loadedIds = null;
		var pending = _active.Values.ToArray();
		_active.Clear();
		var objects = SpawnedObjects.ToArray();
		SpawnedObjects.Clear();
		foreach (var source in pending) Cancel(source);
		foreach (var obj in objects) DestroyInstance(obj);
	}

	private static void Cancel(CancellationTokenSource source)
	{
		try { source.Cancel(); }
		catch (Exception ex) { Logger.Error(ex); }
	}

	private void CancelObject(string id)
	{
		_skipped?.Add(id);
		if (!_active.TryGetValue(id, out var source)) return;
		_active.Remove(id);
		Cancel(source);
	}

	private static void DestroyInstance(MapEditorObject? obj)
	{
		if (obj == null) return;
		try { obj.Destroy(); }
		catch (Exception ex) { Logger.Error(ex); }
	}

	private void Track(GameObject? instance, string id, SerializableObject data, Room room, int generation, CancellationToken token, bool restoreIndicator = false)
	{
		if (instance == null) return;
		if (generation != Generation || token.IsCancellationRequested || room.Base == null)
		{
			UnityEngine.Object.Destroy(instance);
			return;
		}
		MapEditorObject obj;
		try
		{
			obj = instance.AddComponent<MapEditorObject>().Init(data, Name, id, room);
			SpawnedObjects.Add(obj);
			_loadedIds?.Add(id);
		}
		catch
		{
			UnityEngine.Object.Destroy(instance);
			throw;
		}
		if (restoreIndicator)
		{
			try { IndicatorObject.TrySpawnOrUpdateIndicator(obj); }
			catch (Exception ex) { Logger.Error(ex); }
		}
	}

	public void SpawnObject<T>(string id, T serializableObject) where T : SerializableObject
	{
		if (_unloaded) return;
		int generation = Generation;
		List<Room> rooms = serializableObject.GetRooms();
		try
		{
			foreach (Room room in rooms)
			{
				if (generation != Generation) return;
				if (room.Base == null || (serializableObject.Index >= 0 && serializableObject.Index != room.GetRoomIndex()))
					continue;
				Track(serializableObject.SpawnOrUpdateObject(room), id, serializableObject, room, generation, default);
			}
		}
		finally { ListPool<Room>.Shared.Return(rooms); }
	}

	public Awaitable AsyncSpawnObject<T>(string id, T serializableObject) where T : SerializableObject
		=> SpawnAsync(id, serializableObject);

	internal Awaitable RespawnAsync(string id, SerializableObject data, bool restoreIndicator)
	{
		DestroyObject(id);
		return SpawnAsync(id, data, respawning: true, restoreIndicator: restoreIndicator);
	}

	private async Awaitable SpawnAsync(string id, SerializableObject data, System.Collections.IDictionary? entries = null,
		CancellationTokenSource? batch = null, bool respawning = false, bool restoreIndicator = false)
	{
		if (_unloaded) throw new OperationCanceledException();
		int generation = Generation;
		using var individual = batch == null ? new CancellationTokenSource() : null;
		var source = batch ?? individual!;
		CancellationToken token = source.Token;
		bool IsCurrent() => entries != null ? ReferenceEquals(entries[id], data) : !respawning || OwnsElement(id, data);
		_active.Add(id, source);
		try
		{
			if (respawning) await Awaitable.WaitForSecondsAsync(0.1f, token);
			token.ThrowIfCancellationRequested();
			// Reserve the first room before lookups, so invalid or empty entries are bounded too.
			if (!SpawnFrameScheduler.TryReserve(mapObject: true))
				await SpawnFrameScheduler.WaitForBudgetAsync(token, mapObject: true);
			token.ThrowIfCancellationRequested();

			if (!IsCurrent()) return;
			if (entries != null && data is SerializableDoor door && Door.Get(id) is { } vanillaDoor)
			{
				door.SetupDoor(vanillaDoor.Base);
				return;
			}
			if (data is SerializableLocker locker) locker._prevType = locker.LockerType;
			List<Room> rooms = data.GetRooms();
			try
			{
				bool first = true;
				foreach (Room room in rooms)
				{
					token.ThrowIfCancellationRequested();
					if (room.Base == null || (data.Index >= 0 && data.Index != room.GetRoomIndex())) continue;
					if (!first && !SpawnFrameScheduler.TryReserve(mapObject: true))
						await SpawnFrameScheduler.WaitForBudgetAsync(token, mapObject: true);
					token.ThrowIfCancellationRequested();
					if (!first && !IsCurrent()) return;
					if (room.Base == null) continue;
					first = false;
					GameObject? instance = data is SerializableSchematic schematic
						? await schematic.AsyncSpawnForMap(room, token, this)
						: data.SpawnOrUpdateObject(room);
					if (data is SerializableSchematic && !IsCurrent())
					{
						if (instance != null) UnityEngine.Object.Destroy(instance);
						return;
					}
					Track(instance, id, data, room, generation, token, restoreIndicator);
					token.ThrowIfCancellationRequested();
				}
			}
			finally { ListPool<Room>.Shared.Return(rooms); }
		}
		finally
		{
			if (_active.TryGetValue(id, out var current) && ReferenceEquals(current, source))
				_active.Remove(id);
		}
	}

	public void DestroyObject(string id)
	{
		CancelObject(id);
		_retained.Remove(id);
		_loadedIds?.Remove(id);
		for (int i = SpawnedObjects.Count - 1; i >= 0; --i)
		{
			MapEditorObject obj = SpawnedObjects[i];
			if (obj != null && obj.Id != id) continue;
			SpawnedObjects.RemoveAt(i);
			DestroyInstance(obj);
		}
	}

	public bool TryAddElement<T>(string id, T serializableObject) where T : SerializableObject
	{
		bool dirtyPrevValue = IsDirty;
		IsDirty = true;

		if (Primitives.TryAdd(id, serializableObject))
			return true;

		if (Lights.TryAdd(id, serializableObject))
			return true;

		if (Doors.TryAdd(id, serializableObject))
			return true;

		if (Workstations.TryAdd(id, serializableObject))
			return true;

		if (ItemSpawnpoints.TryAdd(id, serializableObject))
			return true;

		if (PlayerSpawnpoints.TryAdd(id, serializableObject))
			return true;

		if (Capybaras.TryAdd(id, serializableObject))
			return true;

		if (Texts.TryAdd(id, serializableObject))
			return true;

		if (Interactables.TryAdd(id, serializableObject))
			return true;

		if (Schematics.TryAdd(id, serializableObject))
			return true;

		if (Scp079Cameras.TryAdd(id, serializableObject))
			return true;

		if (ShootingTargets.TryAdd(id, serializableObject))
			return true;

		if (Teleports.TryAdd(id, serializableObject))
			return true;

		if (TeslaGates.TryAdd(id, serializableObject))
			return true;

		if (Lockers.TryAdd(id, serializableObject))
			return true;

		if (Waypoints.TryAdd(id, serializableObject))
			return true;

		if (PlayerBlockers.TryAdd(id, serializableObject))
			return true;
		
		if (Generators.TryAdd(id, serializableObject))
			return true;

		IsDirty = dirtyPrevValue;
		return false;
	}

	internal bool OwnsElement(string id, SerializableObject obj) =>
		ReferenceEquals(Primitives.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Lights.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Doors.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Workstations.GetValueOrDefault(id), obj) ||
		ReferenceEquals(ItemSpawnpoints.GetValueOrDefault(id), obj) ||
		ReferenceEquals(PlayerSpawnpoints.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Capybaras.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Texts.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Interactables.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Scp079Cameras.GetValueOrDefault(id), obj) ||
		ReferenceEquals(ShootingTargets.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Schematics.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Teleports.GetValueOrDefault(id), obj) ||
		ReferenceEquals(TeslaGates.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Lockers.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Waypoints.GetValueOrDefault(id), obj) ||
		ReferenceEquals(PlayerBlockers.GetValueOrDefault(id), obj) ||
		ReferenceEquals(Generators.GetValueOrDefault(id), obj);

	public bool TryRemoveElement(string id)
	{
		bool removed = Primitives.Remove(id) ||
			Lights.Remove(id) ||
			Doors.Remove(id) ||
			Workstations.Remove(id) ||
			ItemSpawnpoints.Remove(id) ||
			PlayerSpawnpoints.Remove(id) ||
			Capybaras.Remove(id) ||
			Texts.Remove(id) ||
			Interactables.Remove(id) ||
			Scp079Cameras.Remove(id) ||
			ShootingTargets.Remove(id) ||
			Schematics.Remove(id) ||
			Teleports.Remove(id) ||
			TeslaGates.Remove(id) ||
			Lockers.Remove(id) ||
			Waypoints.Remove(id) ||
			PlayerBlockers.Remove(id) ||
			Generators.Remove(id);
		if (!removed) return false;
		IsDirty = true;
		CancelObject(id);
		return true;
	}
}
