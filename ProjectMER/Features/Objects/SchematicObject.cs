using AdminToys;
using ProjectMER.Performance;
using Stopwatch = System.Diagnostics.Stopwatch;
using InventorySystem.Items.Pickups;
using LabApi.Features.Wrappers;
using MEC;
using Mirror;
using ProjectMER.Events.Arguments;
using ProjectMER.Events.Handlers;
using ProjectMER.Events.Handlers.Internal;
using ProjectMER.Features.Actions;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Elevators;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;
using Utf8Json;
using Utils.NonAllocLINQ;
using Locker = MapGeneration.Distributors.Locker;
using Object = UnityEngine.Object;

namespace ProjectMER.Features.Objects;

public partial class SchematicObject : MonoBehaviour
{
	internal static readonly HashSet<SchematicObject> Active = [];
    internal readonly Dictionary<string,string> Variables = new(StringComparer.Ordinal);
    internal double BlockMs => _blockTicks * 1000d / Stopwatch.Frequency;
    private long _blockTicks;
    internal int NestedCount => _nested?.Count ?? 0;
    internal double BuildMs { get; private set; }
    internal bool FromCache { get; private set; }
    internal int SourceBlocks => _expected - 1;
    internal int LiftCount { get; private set; }
    internal int AnimationCount { get; private set; }
    private int _expected;
    internal int MissingBlocks => Math.Max(0, _expected - ObjectFromId.Values.Count(x=>x) - (_decorations?.Count ?? 0));
    private Dictionary<int, uint>? _decorations;
    /// <summary>Static visuals with no server Transform. Keys are schematic object IDs, values are client network IDs.</summary>
    public IReadOnlyDictionary<int, uint> DecorationNetIds => _decorations ?? NoDecorations;
    private static readonly IReadOnlyDictionary<int, uint> NoDecorations = new Dictionary<int, uint>();
    internal bool AllowAutoVisuals;
    internal int AutoVisuals { get; private set; }
    private List<VisualPlan.Input>? _inputs;
    private List<Transform?>? _parents;
    private VisualPlan? _livePlan;
    private long _spawnStart;
    internal int MergedVisuals { get; private set; }
    private BoxRuns? _boxRuns;
    internal int MergedBoxes { get; private set; }
    internal int SharedColliders { get; private set; }
    internal int SkippedUpdates { get; private set; }

    private static int SpawnCost(SchematicBlockData? block)
    {
        if (block == null) return 1;
        if (block.BlockType == BlockType.NativeLift) return 16;
        return !string.IsNullOrEmpty(block.AnimatorName) || block.BlockType is BlockType.NativePrefab or BlockType.TeslaGate or BlockType.Door ? 3 : 1;
    }

    private const int MaxNestedSchematicDepth = 32;
	private static readonly Dictionary<string, AssetBundle> AnimatorBundles = new(StringComparer.OrdinalIgnoreCase);
	private static readonly Dictionary<string, RuntimeAnimatorController> AnimatorCache = new(StringComparer.OrdinalIgnoreCase);
	private HashSet<string> _schematicAncestry = new(StringComparer.OrdinalIgnoreCase);
	/// <summary>
	/// Gets the schematic name.
	/// </summary>
	public string Name { get; private set; }

	/// <summary>
	/// Gets a schematic directory path.
	/// </summary>
	public string DirectoryPath { get; private set; }

	/// <summary>
	/// Gets or sets the global position of the object.
	/// </summary>
	public Vector3 Position
	{
		get => transform.position;
		set
		{
			transform.position = value;
		}
	}

	/// <summary>
	/// Gets or sets the global rotation of the object.
	/// </summary>
	public Quaternion Rotation
	{
		get => transform.rotation;
		set
		{
			transform.rotation = value;
		}
	}

	/// <summary>
	/// Gets or sets the global euler angles of the object.
	/// </summary>
	public Vector3 EulerAngles
	{
		get => Rotation.eulerAngles;
		set => Rotation = Quaternion.Euler(value);
	}

	/// <summary>
	/// Gets or sets the scale of the object.
	/// </summary>
	public Vector3 Scale
	{
		get => transform.localScale;
		set
		{
			transform.localScale = value;
		}
	}

	public IReadOnlyList<GameObject> AttachedBlocks
	{
		get
		{
			if (_attachedBlocks.Count != 0 && _attachedBlocks.All(x => x != null))
				return _attachedBlocks;

			_attachedBlocks.Clear();
			HashSet<Transform> objectBlocks = new(ObjectFromId.Values.Where(x => x != null));
			foreach (Transform transform in GetComponentsInChildren<Transform>())
			{
				if (transform == this.transform)
					continue;

				// A child schematic root is a block in this object graph; its descendants are not.
				if (transform.GetComponent<SchematicObject>() is { } nested && nested != this)
				{
					_attachedBlocks.Add(transform.gameObject);
					continue;
				}
				if (transform.GetComponentInParent<SchematicObject>() != this && !objectBlocks.Contains(transform))
					continue;

				_attachedBlocks.Add(transform.gameObject);
			}

			// Doors and other passable blocks can be detached from the schematic root.
			foreach (Transform block in objectBlocks)
			{
				if (block == transform || block.GetComponentInParent<SchematicObject>() != null)
					continue;
				_attachedBlocks.Add(block.gameObject);
			}

			return _attachedBlocks;
		}
	}

	public IReadOnlyList<NetworkIdentity> NetworkIdentities
	{
		get
		{
			if (_networkIdentities.Count > 0 && _networkIdentities.All(x => x != null))
				return _networkIdentities;

			_networkIdentities.Clear();
			foreach (GameObject block in AttachedBlocks)
			{
				if (block.TryGetComponent(out NetworkIdentity networkIdentity))
					_networkIdentities.Add(networkIdentity);
			}

			return _networkIdentities;
		}
	}

	public IReadOnlyList<AdminToyBase> AdminToyBases
	{
		get
		{
			if (_adminToyBases.Count > 0 && _adminToyBases.All(x => x != null))
				return _adminToyBases;

			_adminToyBases.Clear();
			foreach (NetworkIdentity netId in NetworkIdentities)
			{
				if (netId.TryGetComponent(out AdminToyBase adminToyBase))
					_adminToyBases.Add(adminToyBase);
			}

			return _adminToyBases;
		}
	}

	public AnimationController AnimationController => AnimationController.Get(this);

	public SchematicObject Init(SchematicObjectDataList data) => Init(data, null);

	private void Prepare(SchematicObjectDataList data, SchematicObject? parent)
	{
		_spawnStart = Stopwatch.GetTimestamp();
        _blockTicks = 0;
        BuildMs = 0;
        FromCache = data.CacheHit;
		_building = true;
		_pendingActions?.Clear();
		DirectoryPath = data.Path ?? string.Empty;
		Name = Path.GetFileNameWithoutExtension(DirectoryPath);
		_schematicAncestry = new HashSet<string>(parent == null ? Array.Empty<string>() : parent._schematicAncestry, StringComparer.OrdinalIgnoreCase);
		_schematicAncestry.Add(SchematicIdentity(DirectoryPath, Name));
		Active.Add(this);
		LoadRigidbodyData();
		IndexBlocks(data.Blocks, data.RootObjectId);
		if (ProjectMER.Singleton.Config!.UseClientSideStaticToys && TryGetComponent(out NetworkIdentity identity) &&
		    !GetComponentInParent<AnimatorMarker>() && !GetComponentInParent<CullingZoneObject>() &&
		    !GetComponentInParent<ElevatorBinding>())
			_decorationParent = identity.netId;
		if (!GetComponentInParent<DamageableObject>() && !GetComponentInParent<CullingZoneObject>() &&
		    !GetComponentInParent<ElevatorBinding>() && !_rigidbodyData.ContainsKey(data.RootObjectId) &&
		    !_actionTargets.Contains(data.RootObjectId))
			_collisionSpaces = new() { [data.RootObjectId] = Matrix4x4.identity };
        _expected = _blocksById.Count + 1;
        LiftCount = _blocksById.Values.Count(b => b.BlockType == BlockType.NativeLift);
		_independentElevators = IndependentElevatorLayout.Index(_blocksById.Values, _blocksById, data.RootObjectId, Name);

		ObjectFromId = new Dictionary<int, Transform>(data.Blocks.Count + 1)
		{
			{ data.RootObjectId, transform },
		};

		ActionHostsByObjectId.Clear();
		ActionsByObjectId.Clear();
	}

	private SchematicObject Init(SchematicObjectDataList data, SchematicObject? parent, CullingZoneObject? inheritedZone = null)
	{
		Prepare(data, parent);
		if (inheritedZone != null)
			CreateRecursiveCullingZone(inheritedZone, data.RootObjectId, data.Blocks, transform);
		else
			CreateRecursiveFromID(data.RootObjectId, data.Blocks, transform);
		return Finish(data);
	}

	private SchematicObject Finish(SchematicObjectDataList data)
	{
		if (_inputs != null)
		{
			var plan = VisualPlan.Get(_inputs.ToArray(), SchematicCache.Epoch);
			foreach (var part in plan.Parts) PublishPart(plan, part, _parents![part.Index]);
			_inputs = null;
			_parents = null;
		}
		BindCameras();
		_actionTargets.Clear();
		CompleteIndependentElevators();
		_boxRuns = null;
		_surfaces = null;
		_collisionSpaces = null;
		var damageIndex = _damageables == null ? null : _childrenByParentId;
		_childrenByParentId = [];
		_blocksById = [];
		_schematicObjectIds.Clear();
		AddRigidbodies();
		_rigidbodyData.Clear();
		AddAnimators();
		
		// Each blocker initializes itself after spawn. Only schedule work for present types.
		if (_zones is { } zones)
			Timing.CallDelayed(.4f, () => { if (this) InitCullingZones(zones); });
		if (_damageables is { } damageables)
			Timing.CallDelayed(.7f, () =>
			{
				if (!this) return;
				foreach (var damageable in damageables)
					if (damageable && damageable.SchematicObject == this)
						damageable.RegisterIndexed(damageIndex!);
			});
		if (_lockers is { } lockers)
			Timing.CallDelayed(2f, () =>
			{
				if (!this) return;
				foreach (var locker in lockers)
				{
					if (!locker) continue;
					foreach (var pickup in locker.GetComponentsInChildren<ItemPickupBase>())
						if (pickup.TryGetComponent(out Rigidbody body)) body.isKinematic = false;
				}
			});
		_zones = null;
		_damageables = null;
		_lockers = null;
		_lockerScratch = null;

		BuildMs = (Stopwatch.GetTimestamp() - _spawnStart) * 1000d / Stopwatch.Frequency;
        if (ProjectMER.Singleton.Config!.AutoOptimization)
            PrefabCosts.RecordModel(Name, data.Blocks.Count, AutoVisuals, MergedVisuals, data.CacheHit, BuildMs);
		Schematic.OnSchematicSpawned(new(this, Name));
		_building = false;
		if (_pendingActions != null)
		{
			while (_pendingActions.Count > 0 && this)
			{
				var item = _pendingActions.Dequeue();
				if (item.Player == null || !item.Player.IsDestroyed)
					RunActionsByEventId(item.Id, item.Event, item.Player);
			}
			_pendingActions = null;
		}
		return this;
	}

	public Awaitable<SchematicObject?> AsyncInit(SchematicObjectDataList data) => AsyncInit(data, null);

	private async Awaitable<SchematicObject?> AsyncInit(SchematicObjectDataList data, SchematicObject? parent, CullingZoneObject? inheritedZone = null)
	{
		if (!SpawnFrameScheduler.TryReserve())
			await SpawnFrameScheduler.WaitForBudgetAsync(destroyCancellationToken);
		Prepare(data, parent);
		if (LiftCount > 0 || !SpawnFrameScheduler.TryReserve())
			await SpawnFrameScheduler.WaitForBudgetAsync(destroyCancellationToken);
		if (inheritedZone != null)
			await AsyncCreateRecursiveCullingZone(inheritedZone, data.RootObjectId, data.Blocks, transform);
		else
			await AsyncCreateRecursiveFromId(data.RootObjectId, data.Blocks, transform);
		if (_inputs != null)
		{
			var token = destroyCancellationToken;
			var plan = await CompileVisuals(_inputs, token);
			foreach (var part in plan.Parts)
			{
				if (!SpawnFrameScheduler.TryReserve())
					await SpawnFrameScheduler.WaitForBudgetAsync(token);
				token.ThrowIfCancellationRequested();
				PublishPart(plan, part, _parents![part.Index]);
			}
			if (parent == null && data.Blocks.Count == plan.Source.Length && ObjectFromId.Count == 1)
				_livePlan = plan;
			_inputs = null;
			_parents = null;
		}
		if (destroyCancellationToken.IsCancellationRequested)
		{
			return null;
		}

		return Finish(data);
	}

	private async Awaitable AsyncCreateRecursiveFromId(int id, List<SchematicBlockData> blocks,
		Transform parentGameObject)
	{
		_blocksById.TryGetValue(id, out var blockData);
		var profile = blockData == null ? null : PrefabCosts.For(blockData);
		long prediction = profile?.PredictedTicks ?? 0;
		int cost = SpawnCost(blockData);
		if (!SpawnFrameScheduler.TryReserve(cost: cost, predictedTicks: prediction))
			await SpawnFrameScheduler.WaitForBudgetAsync(destroyCancellationToken, cost: cost, predictedTicks: prediction);

		if (destroyCancellationToken.IsCancellationRequested)
		{
			return;
		}
		
		if (blockData?.BlockType == BlockType.Schematic)
		{
			await SpawnNestedAsync(blockData, parentGameObject, null);
			return;
		}
		Transform? childGameObjectTransform = transform; // Create the object first before creating children.

		if (blockData != null)
			childGameObjectTransform = CreateMeasured(blockData, parentGameObject, profile);

		if (childGameObjectTransform == null)
			return;

		

		bool isCullingZone = childGameObjectTransform.TryGetComponent<CullingZoneObject>(out var cullingZoneObject);

		// Gets all the ObjectIds of all the schematic blocks inside "blocks" argument.
		foreach (SchematicBlockData block in GetChildren(id))
		{
			if (_schematicObjectIds.Contains(block.ParentId)) // The block is a child of some schematic inside "parentSchematics" array, therefore it will be skipped to avoid spawning it and its children twice.
				continue;

			if (isCullingZone)
			{
				await AsyncCreateRecursiveCullingZone(cullingZoneObject!, block.ObjectId, blocks, childGameObjectTransform);
				continue;
			}

			await AsyncCreateRecursiveFromId(block.ObjectId, blocks, childGameObjectTransform); // The child now becomes the parent
		}

		if (isCullingZone)
			cullingZoneObject!.Init();
	}

	private void CreateRecursiveFromID(int id, List<SchematicBlockData> blocks, Transform parentGameObject)
	{
		_blocksById.TryGetValue(id, out var blockData);
		if (blockData?.BlockType == BlockType.Schematic)
		{
			SpawnNested(blockData, parentGameObject, null);
			return;
		}
		Transform? childGameObjectTransform = transform; // Create the object first before creating children.

		if (blockData != null)
			childGameObjectTransform = CreateObject(blockData, parentGameObject);

		if (childGameObjectTransform == null)
			return;
		
		
		var isCullingZone = childGameObjectTransform.TryGetComponent<CullingZoneObject>(out var cullingZoneObject);
		// Gets all the ObjectIds of all the schematic blocks inside "blocks" argument.
		foreach (SchematicBlockData block in GetChildren(id))
		{
			if (_schematicObjectIds.Contains(block.ParentId)) // The block is a child of some schematic inside "parentSchematics" array, therefore it will be skipped to avoid spawning it and its children twice.
				continue;
			if (isCullingZone)
			{
				CreateRecursiveCullingZone(cullingZoneObject, block.ObjectId, blocks, childGameObjectTransform);
				continue;
			}
			CreateRecursiveFromID(block.ObjectId, blocks, childGameObjectTransform); // The child now becomes the parent
		}
		if (isCullingZone)
			cullingZoneObject.Init();
	}
	
	private async Awaitable AsyncCreateRecursiveCullingZone(CullingZoneObject cullingZoneObject, int id,
		List<SchematicBlockData> blocks, Transform parentGameObject)
	{
		_blocksById.TryGetValue(id, out var blockData);
		var profile = blockData == null ? null : PrefabCosts.For(blockData);
		long prediction = profile?.PredictedTicks ?? 0;
		int cost = SpawnCost(blockData);
		if (!SpawnFrameScheduler.TryReserve(cost: cost, predictedTicks: prediction))
			await SpawnFrameScheduler.WaitForBudgetAsync(destroyCancellationToken, cost: cost, predictedTicks: prediction);

		if (destroyCancellationToken.IsCancellationRequested)
		{
			return;
		}
		
		if (blockData?.BlockType == BlockType.Schematic)
		{
			await SpawnNestedAsync(blockData, parentGameObject, cullingZoneObject);
			return;
		}
		Transform? childGameObjectTransform = transform;

		if (blockData != null)
			childGameObjectTransform = CreateMeasured(blockData, parentGameObject, profile);

		if (childGameObjectTransform == null)
			return;

		if (childGameObjectTransform.TryGetComponent<CullingZoneObject>(out var cullingZone))
		{
			cullingZoneObject = cullingZone;
		}
		else if (blockData != null)
		{
			cullingZoneObject.RegisterObject(childGameObjectTransform.gameObject, blockData.BlockType);
		}

		

		foreach (SchematicBlockData block in GetChildren(id))
		{
			if (_schematicObjectIds.Contains(block.ParentId))
				continue;

			await AsyncCreateRecursiveCullingZone(cullingZoneObject, block.ObjectId, blocks, childGameObjectTransform);
		}
	}

	private void CreateRecursiveCullingZone(CullingZoneObject cullingZoneObject, int id, List<SchematicBlockData> blocks, Transform parentGameObject)
	{
		_blocksById.TryGetValue(id, out var blockData);
		if (blockData?.BlockType == BlockType.Schematic)
		{
			SpawnNested(blockData, parentGameObject, cullingZoneObject);
			return;
		}
		Transform? childGameObjectTransform = transform; // Create the object first before creating children.

		if (blockData != null)
			childGameObjectTransform = CreateObject(blockData, parentGameObject);

		if (childGameObjectTransform == null)
			return;

		if (childGameObjectTransform.TryGetComponent<CullingZoneObject>(out var cullingZone))
		{
			cullingZoneObject = cullingZone;
		}
		else if (blockData != null)
		{
			cullingZoneObject.RegisterObject(childGameObjectTransform.gameObject, blockData.BlockType);
		}
		
		

		// Gets all the ObjectIds of all the schematic blocks inside "blocks" argument.
		foreach (SchematicBlockData block in GetChildren(id))
		{
			if (_schematicObjectIds.Contains(block.ParentId)) // The block is a child of some schematic inside "parentSchematics" array, therefore it will be skipped to avoid spawning it and its children twice.
				continue;

			CreateRecursiveCullingZone(cullingZoneObject, block.ObjectId, blocks, childGameObjectTransform); // The child now becomes the parent
		}
	}

	private static string SchematicIdentity(string path, string name) =>
		string.IsNullOrWhiteSpace(path)
			? "name:" + name
			: Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

	private bool ResolveNested(SchematicBlockData block, out string name, out string? folder)
	{
		if (!block.TryGetSchematicReference(out name, out folder)) return false;
		if (_schematicAncestry.Count < MaxNestedSchematicDepth) return true;
		Logger.Warn($"Skipping '{name}' in '{Name}': nesting limit of {MaxNestedSchematicDepth} reached.");
		return false;
	}

	private SchematicObject? PrepareNested(SchematicBlockData block, Transform parent, CullingZoneObject? zone, string name, ref SchematicObjectDataList data)
	{
		if (data == null)
		{
			Logger.Error($"Cannot load nested schematic '{name}' for block '{block.Name}' in '{Name}'.");
			return null;
		}

		var ev = new SchematicSpawningEventArgs(data, name);
		Schematic.OnSchematicSpawning(ev);
		if (!ev.IsAllowed)
			return null;
		if (ev.Data?.Blocks == null)
		{
			Logger.Error($"Invalid nested schematic data for '{name}' in '{Name}'.");
			return null;
		}
		if (string.IsNullOrWhiteSpace(ev.Data.Path))
			ev.Data.Path = data.Path;
		data = ev.Data;
		if (_schematicAncestry.Contains(SchematicIdentity(data.Path, name)))
		{
			Logger.Warn($"Skipping circular schematic reference '{Name}' -> '{name}'.");
			return null;
		}

		// The parent knows only this root; all descendant IDs belong to the child.
		var root = CreateObject(block, parent);
		if (root == null)
			return null;
		if (zone != null)
			zone.RegisterObject(root.gameObject, block.BlockType);
		var child = root.gameObject.AddComponent<SchematicObject>();
		child.AllowAutoVisuals = AllowAutoVisuals && !ev.PreserveTransforms && zone == null &&
		    _collisionSpaces?.ContainsKey(block.ParentId) == true &&
		    !_actionTargets.Contains(block.ObjectId) && !_rigidbodyData.ContainsKey(block.ObjectId) &&
		    string.IsNullOrEmpty(block.AnimatorName);
		(_nested ??= []).Add(child);
		return child;
	}

	private void SpawnNested(SchematicBlockData block, Transform parent, CullingZoneObject? zone)
	{
		try
		{
			if (!ResolveNested(block, out var name, out var folder)) return;
			MapUtils.TryGetSchematicDataByName(folder ?? ProjectMER.SchematicsDir, name, out var data);
			var child = PrepareNested(block, parent, zone, name, ref data);
			if (child != null)
				child.Init(data, this, zone);
		}
		catch (Exception exception)
		{
			DiscardNested(block, exception);
		}
	}

	private async Awaitable SpawnNestedAsync(SchematicBlockData block, Transform parent, CullingZoneObject? zone)
	{
		try
		{
			if (!ResolveNested(block, out var name, out var folder)) return;
			var token = destroyCancellationToken;
			var data = (await MapUtils.LoadSchematicAsync(folder, name, token))!;
			if (!SpawnFrameScheduler.TryReserve()) await SpawnFrameScheduler.WaitForBudgetAsync(token);
			token.ThrowIfCancellationRequested();
			var child = PrepareNested(block, parent, zone, name, ref data);
			if (child != null)
				await child.AsyncInit(data, this, zone);
		}
		catch (OperationCanceledException) when (!this || destroyCancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception exception)
		{
			DiscardNested(block, exception);
		}
	}

	private void DiscardNested(SchematicBlockData block, Exception exception)
	{
		if (ObjectFromId.TryGetValue(block.ObjectId, out var root))
		{
			ObjectFromId.Remove(block.ObjectId);
			_animators.Remove(root.gameObject);
			ActionHostsByObjectId.Remove(block.ObjectId);
			ActionsByObjectId.Remove(block.ObjectId);
			DestroyIfSpawned(root);
		}
		Logger.Error($"Failed to initialize nested block '{block.Name}' in '{Name}': {exception.Message}");
	}

	private Dictionary<int, Transform>? _childSpaces;
	internal Transform ChildSpace(int parentId, Transform parent) =>
		_childSpaces != null && _childSpaces.TryGetValue(parentId, out var axes) && axes ? axes : parent;

	private List<SchematicBlockData>? _zones;
	private List<DamageableObject>? _damageables;
	private List<Locker>? _lockers;
	private List<Locker>? _lockerScratch;
	private Dictionary<int, SchematicBlockData>? _emissiveTargets;
	internal Color ActionColor(int id, Color color) =>
		_emissiveTargets != null && _emissiveTargets.TryGetValue(id, out var block) ? block.PrimitiveColor(color) : color;
	private List<PickupRegistration>? _buttons;
	internal void TrackButton(PickupRegistration owner) => (_buttons ??= []).Add(owner);

	// Only plain Empty ancestors can share a collision space. Keep signed axes and
	// exact matrix equality so opposite faces and adjacent thin floors stay separate.
	private Dictionary<int, Matrix4x4>? _collisionSpaces;
	private HashSet<(PrimitiveToyType, PrimitiveFlags, Matrix4x4)>? _surfaces;

	// Match Studio15 SafePhysicsFields for both primitives and their Empty ancestors.
	// Extensions can change collision behaviour even when the geometry is identical.
	private static bool SafePhysicsFields(Dictionary<string, object>? properties)
	{
		if (properties == null) return true;
		foreach (var pair in properties)
		{
			switch (pair.Key)
			{
				case "PrimitiveType": case "PrimitiveFlags": case "Color": case "Static":
				case "MovementSmoothing": case "Outline": case "OutlineColor": case "OutlineWidth":
				case "EmissionIntensity": case "CompactVisual": case "Collidable": break;
				case "Scp106Passable": case "GhostlyPassable": case "Damageable":
					if (pair.Value is not false) return false;
					break;
				default: return false;
			}
		}
		return true;
	}

	private SchematicBlockData ShareSurface(SchematicBlockData block)
	{
		if (_collisionSpaces == null || !_collisionSpaces.TryGetValue(block.ParentId, out var parent) ||
		    _actionTargets.Contains(block.ObjectId) || _rigidbodyData.ContainsKey(block.ObjectId)) return block;
		var props = block.Properties;
		if (!SafePhysicsFields(props)) return block;
		var isPrimitive = block.BlockType == BlockType.Primitive;
		var flags = PrimitiveFlags.None;
		if (isPrimitive)
		{
			if (props == null || !props.ContainsKey("PrimitiveType") || _childrenByParentId.ContainsKey(block.ObjectId))
				return block;
			flags = block.GetPrimitiveFlags();
			if ((flags & PrimitiveFlags.Collidable) == 0) return block;
		}

		var pose = parent * Matrix4x4.TRS(block.Position, Quaternion.Euler(block.Rotation), block.PlacementScale);
		var determinant = pose.determinant;
		if (determinant == 0 || float.IsNaN(determinant) || float.IsInfinity(determinant)) return block;
		if (!isPrimitive)
		{
			_collisionSpaces[block.ObjectId] = pose;
			return block;
		}
		var type = (PrimitiveToyType)Convert.ToInt32(props!["PrimitiveType"]);
		if ((_surfaces ??= new()).Add((type, flags & ~PrimitiveFlags.Visible, pose))) return block;
		SharedColliders++;
		return block.VisualCopy();
	}

	private Transform? CreateMeasured(SchematicBlockData block, Transform parent, PrefabCosts.Profile? profile)
	{
		if (profile == null) return CreateObject(block, parent);
		long start = Stopwatch.GetTimestamp();
		var result = CreateObject(block, parent);
		if (result != null) profile.Observe(start);
		return result;
	}

    // Synchronous block work only: exclude scheduler waits and nested builds.
    private Transform? CreateObject(SchematicBlockData block, Transform parentTransform)
    {
        long start = Stopwatch.GetTimestamp();
        try { return CreateBlock(block, parentTransform); }
        finally { _blockTicks += Stopwatch.GetTimestamp() - start; }
    }

    private Transform? CreateBlock(SchematicBlockData block, Transform parentTransform)
	{
		if (block == null)
			return null;

		var networkParent = parentTransform;
		parentTransform = ChildSpace(block.ParentId, parentTransform);
		bool correctedParent = parentTransform != networkParent;
		if (block.BlockType == BlockType.NativeLift)
		{
			if (_childrenByParentId.ContainsKey(block.ObjectId) || _rigidbodyData.ContainsKey(block.ObjectId))
				throw new InvalidDataException($"整梯 {block.Name} 不能带子方块或刚体。");
			Transform lift = NativeLiftInstance.Spawn(block, parentTransform);
			ObjectFromId.Add(block.ObjectId, lift);
			return lift;
		}
		if (block.BlockType == BlockType.ElevatorBinding)
		{
			IndependentElevatorLayout? independent = null;
			if (IndependentElevatorLayout.GetId(block) is { } id &&
			    (!_independentElevators.TryGetValue(id, out independent) || !independent.TryCreateController(this, parentTransform)))
				return null;
			var anchor = ElevatorBindingObject.Create(block, parentTransform, independent);
            if (!anchor) return null;
            ObjectFromId.Add(block.ObjectId, anchor!);
            return anchor;
        }

		// The legacy opt-in path remains available to plugins. Automatic compaction
		// is limited to map-owned leaves with a known, stable network parent.
		if (!correctedParent && _decorationParent != 0 && block.BlockType == BlockType.Primitive &&
		    block.Properties != null && !_actionTargets.Contains(block.ObjectId) &&
		    !_childrenByParentId.ContainsKey(block.ObjectId) && !_rigidbodyData.ContainsKey(block.ObjectId) &&
		    string.IsNullOrEmpty(block.AnimatorName) && SafePhysicsFields(block.Properties) &&
		    block.GetPrimitiveFlags() == PrimitiveFlags.Visible)
		{
			bool manual = parentTransform == transform &&
			    block.Properties.TryGetValue("CompactVisual", out var compact) && compact is true &&
			    block.ShouldCreateClientSideToy();
			if (manual || CanAutoCompact(block))
			{
				uint netId = parentTransform == transform ? _decorationParent :
				    parentTransform.TryGetComponent(out NetworkIdentity parentId) ? parentId.netId : 0;
				if (netId != 0)
				{
					RegisterDecoration(block, netId, !manual ? parentTransform : null);
					if (!manual) AutoVisuals++;
					return null;
				}
			}
		}
        bool animated = !string.IsNullOrEmpty(block.AnimatorName) || parentTransform.GetComponentInParent<AnimatorMarker>() != null;
        if (!correctedParent && !animated && block.BlockType is BlockType.Primitive or BlockType.Empty)
            block = ShareSurface(block);
        if (!correctedParent && !animated && !_actionTargets.Contains(block.ObjectId) && !_childrenByParentId.ContainsKey(block.ObjectId) && block.ShouldCreateClientSideToy()
            && parentTransform.GetComponentInParent<CullingZoneObject>() == null
            && parentTransform.GetComponentInParent<ElevatorBinding>() == null
            && !_rigidbodyData.ContainsKey(block.ObjectId)
            && block.Properties != null && !block.Properties.Keys.Any(k => k.StartsWith("Action", StringComparison.OrdinalIgnoreCase)))
            return CreateClientSideToy(block, parentTransform);

        GameObject? gameObject = block.Create(this, parentTransform);
		
		if (gameObject == null)
			return null;
		// The correction transforms have no Mirror identity. Bake their local
		// offset into the toy and keep its parent visible to the network.
		if (correctedParent && gameObject.transform.parent == parentTransform &&
		    gameObject.TryGetComponent(out AdminToyBase childToy))
		{
			gameObject.transform.SetParent(networkParent, true);
			childToy.NetworkIsStatic = false;
		}
        if (block.BlockType == BlockType.NativePrefab && !gameObject.TryGetComponent(out NetworkIdentity _))
        {
            Logger.Warn($"Native prefab '{block.Name}' has no NetworkIdentity and cannot be network spawned.");
            Object.Destroy(gameObject);
            return null;
        }

		if (block.BlockType == BlockType.Camera)
			gameObject.GetComponent<Scp079CameraToy>()?.SetRoom(null, null);

		if (block.BlockType != BlockType.Teleport && block.BlockType != BlockType.PlayerSpawnPoint)
			NetworkServer.Spawn(gameObject);
		
		if (block.BlockType == BlockType.Primitive && gameObject.TryGetComponent<AdminToys.PrimitiveObjectToy>(out var plane))
            PlaneCollision.Apply(plane);
        ObjectFromId.Add(block.ObjectId, gameObject.transform);
		if (block.CacheConnectorPose && gameObject.TryGetComponent(out NetworkIdentity pipe)) RecordPipe(block.ObjectId, pipe);
		if (block.BlockType == BlockType.Primitive && block.Properties?.ContainsKey("EmissionIntensity") == true &&
		    _actionTargets.Contains(block.ObjectId)) (_emissiveTargets ??= [])[block.ObjectId] = block;
		if (block.BlockType == BlockType.CullingZone) (_zones ??= []).Add(block);
		if (block.BlockType == BlockType.Empty && gameObject.TryGetComponent(out DamageableObject damageable))
			(_damageables ??= []).Add(damageable);
		if (block.BlockType is BlockType.Locker or BlockType.NativePrefab or BlockType.MirrorPrefab && !block.IsPipe)
		{
			gameObject.GetComponentsInChildren(false, _lockerScratch ??= new List<Locker>());
			if (_lockerScratch.Count != 0) (_lockers ??= []).AddRange(_lockerScratch);
		}
		// Creation is parent-first even if an old JSON file lists the children first.
		// Keep that order on drag too, so detached children don't lag one update.
		if (block.BlockType is BlockType.Workstation or BlockType.Locker or BlockType.Door or
		    BlockType.CullingParent or BlockType.MirrorPrefab or BlockType.NativePrefab or BlockType.Generator ||
		    (block.BlockType == BlockType.TeslaGate && gameObject.TryGetComponent(out TeslaGate _)))
			MovementBlocks.Add(block);
		if (block.UseModelPose && _childrenByParentId.ContainsKey(block.ObjectId) &&
		    PrefabManager.TryGetModelPose(gameObject.transform, out var pose))
		{
			var axes = pose.ChildSpace(gameObject.transform, block.PlacementScale);
			if (axes != gameObject.transform) (_childSpaces ??= []).Add(block.ObjectId, axes);
		}
		if (animated && gameObject.TryGetComponent(out AdminToyBase animatedToy))
        {
            animatedToy.NetworkIsStatic = false;
            int hz = ProjectMER.Singleton.Config!.AnimationSyncHz;
            if (hz > 0) animatedToy.syncInterval = Mathf.Max(animatedToy.syncInterval, 1f / Mathf.Clamp(hz, 1, 60));
            if (hz > 0 && block.BlockType is BlockType.Primitive or BlockType.Light or BlockType.Text &&
                !_actionTargets.Contains(block.ObjectId) && !_rigidbodyData.ContainsKey(block.ObjectId) &&
                !_childrenByParentId.ContainsKey(block.ObjectId) &&
                (animatedToy is not AdminToys.PrimitiveObjectToy prim || (prim.NetworkPrimitiveFlags & AdminToys.PrimitiveFlags.Collidable) == 0))
            {
                AnimationDistance.Track(animatedToy);
                if (AllowAutoVisuals && _collisionSpaces?.ContainsKey(block.ParentId) == true &&
                    block.BlockType == BlockType.Primitive && block.GetPrimitiveFlags() == PrimitiveFlags.Visible &&
                    !string.IsNullOrEmpty(block.AnimatorName) && SafePhysicsFields(block.Properties) &&
                    block.Properties != null && block.Scale.magnitude <= 1.8f)
                    (_sleepable ??= []).Add(gameObject);
            }
        }

		if (ProjectMER.Singleton.Config.ActionEnabled)
		{
			RegisterActionHost(block);

			if (block.BlockType == BlockType.Interactable)
			{
				ActionInteractableToy.Register(block, InteractableToy.Get(gameObject.GetComponent<InvisibleInteractableToy>()), this);
			}
		}

		if (TryGetAnimatorController(block.AnimatorName, out RuntimeAnimatorController animatorController))
		{
			_animators.Add(gameObject, animatorController);
			gameObject.AddComponent<AnimatorMarker>();
		}

		return gameObject.transform;
	}

	private uint _decorationParent;
	private string? _lastVisualColor;
	private Color _lastVisualBase;

	private bool CanAutoCompact(SchematicBlockData block)
	{
		// The collision-space index contains only unanimated, plain Empty ancestors.
		if (!AllowAutoVisuals || !ProjectMER.Singleton.Config!.AutoOptimization ||
		    _collisionSpaces == null || !_collisionSpaces.ContainsKey(block.ParentId)) return false;
		var props = block.Properties;
		return (!props.TryGetValue("Static", out var stationary) || stationary is true) &&
		       (!props.TryGetValue("CompactVisual", out var compact) || compact is true) &&
		       (!props.TryGetValue("Collidable", out var collision) || collision is false);
	}

	private void RegisterDecoration(SchematicBlockData block, uint parentNetId, Transform? parent)
	{
		var color = VisualColor(block);
		var type = (PrimitiveToyType)Convert.ToInt32(block.Properties["PrimitiveType"]);
		bool stream = parent && ProjectMER.Singleton.Config!.StreamDecorations &&
		    type is PrimitiveToyType.Cube or PrimitiveToyType.Sphere or PrimitiveToyType.Cylinder &&
		    Streamable(parent!, block.Scale, color);
		if (parent && type == PrimitiveToyType.Cube && Mergeable(block, color))
		{
			(_inputs ??= []).Add(Input(block, color, stream));
			(_parents ??= []).Add(stream ? parent : null);
			return;
		}
		var visual = new ClientSidePrimitive
		{
			NetId = NetworkIdentity.GetNextNetworkId(), ParentNetId = parentNetId,
			LocalPosition = block.Position, LocalRotation = Quaternion.Euler(block.Rotation), Scale = block.Scale,
			Type = type, Color = color, IsStatic = true, Flags = PrimitiveFlags.Visible
		};
		(_decorations ??= []).Add(block.ObjectId, visual.NetId);
		ClientSideToyManager.Register(visual, stream ? parent : null);
	}

	private Transform? CreateClientSideToy(SchematicBlockData block, Transform parentTransform)
	{
		bool boxAnchor = block.BlockType == BlockType.Primitive && SafePhysicsFields(block.Properties) &&
		    !block.Properties.ContainsKey("Collidable") &&
		    (PrimitiveToyType)Convert.ToInt32(block.Properties["PrimitiveType"]) == PrimitiveToyType.Cube &&
		    block.GetPrimitiveFlags() == (PrimitiveFlags.Visible | PrimitiveFlags.Collidable);
		bool pool = (boxAnchor || block.BlockType == BlockType.Light) && AllowAutoVisuals &&
		    _collisionSpaces?.ContainsKey(block.ParentId) == true &&
		    ProjectMER.Singleton.Config is { AutoOptimization: true, ReuseStaticToys: true };
		ClientSideToyAnchor anchor = pool ? StaticToyPool.Rent(block, boxAnchor) : block.CreateClientSideToyAnchor();
		var anchorGameObject = anchor.gameObject;
		anchorGameObject.name = block.Name;

		Transform objectTransform = anchorGameObject.transform;
		objectTransform.SetParent(parentTransform);
		objectTransform.SetLocalPositionAndRotation(block.Position, Quaternion.Euler(block.Rotation));
		objectTransform.localScale = block.Scale;
		
		if (!block.TryCreateClientSideToy(anchor, parentTransform, out ClientSideAdminToy? clientSideToy))
		{
			GameObject.Destroy(anchorGameObject);
			return null;
		}

		if (AllowAutoVisuals && _collisionSpaces?.ContainsKey(block.ParentId) == true &&
		    ProjectMER.Singleton.Config is { AutoOptimization: true, MergeStaticBoxColliders: true } &&
		    clientSideToy is ClientSidePrimitive { Type: PrimitiveToyType.Cube, Flags: var flags } &&
		    flags == (PrimitiveFlags.Collidable | PrimitiveFlags.Visible) &&
		    SafePhysicsFields(block.Properties) &&
		    !block.Properties.ContainsKey("Collidable") && anchor.TryGetComponent<BoxCollider>(out var box))
			MergedBoxes += (_boxRuns ??= new BoxRuns()).Add(box);

		bool stable = AllowAutoVisuals && _collisionSpaces?.ContainsKey(block.ParentId) == true &&
		    ProjectMER.Singleton.Config!.AutoOptimization && clientSideToy!.ParentNetId != 0;
		if (stable && clientSideToy is ClientSidePrimitive { Type: PrimitiveToyType.Cube } wall &&
		    wall.Flags == (PrimitiveFlags.Visible | PrimitiveFlags.Collidable) && wall.Color.a == 1f &&
		    SafePhysicsFields(block.Properties) && anchor.TryGetComponent<BoxCollider>(out var solid))
			OpaqueWalls.Track(wall, solid);
		bool light = stable && ProjectMER.Singleton.Config is { StreamDecorations: true, StreamStaticLights: true } &&
		    clientSideToy is ClientSideLightSourceToy { LightType: LightType.Point or LightType.Spot,
		        LightRange: > 0 and <= 40, LightIntensity: > 0 } &&
		    block.Properties.Keys.All(k => k is "Static" or "Color" or "Intensity" or "Range" or "LightType"
		        or "ShadowType" or "Shadows" or "Shape" or "SpotAngle" or "InnerSpotAngle"
		        or "ShadowStrength" or "Flicker" or "FlickerZone" or "MovementSmoothing");
		ClientSideToyManager.Register(clientSideToy!, light ? parentTransform : null);
		if (pool && (boxAnchor || light)) (_reusable ??= []).Add((block.ObjectId, anchor));
		ObjectFromId.Add(block.ObjectId, objectTransform);
		return objectTransform;
	}

	private void RegisterActionHost(SchematicBlockData block)
	{
		if (ActionHostsByObjectId.ContainsKey(block.ObjectId))
			return;

		if (!ActionEventSerialization.TryReadActions(block.Properties, out var actionEvents))
			return;
			
		ActionEventHostObject actionHost = new(this, block.ObjectId);
		actionHost.SetActionEvents(actionEvents);

		ActionHostsByObjectId[block.ObjectId] = actionHost;
		ActionsByObjectId[block.ObjectId] = actionHost.ActionsByEventId;
	}

	public bool TryGetActionsByEventId(int objectId, string eventId, out List<ActionGame> actions)
	{
		actions = null!;

		if (!ActionsByObjectId.TryGetValue(objectId, out Dictionary<string, List<ActionGame>> actionsByEventId))
			return false;

		return actionsByEventId.TryGetValue(eventId, out actions);
	}

	internal readonly List<SchematicBlockData> MovementBlocks = [];

	// Track the last published pose per instance, not the previous drag sample.
	private Dictionary<int, (uint net, Vector3 pos, Quaternion rot, Vector3 scale)>? _publishedPipes;
	internal void RecordPipe(int id, NetworkIdentity identity)
	{
		var t = identity.transform;
		(_publishedPipes ??= [])[id] = (identity.netId, t.position, t.rotation, t.localScale);
	}

	internal bool PipeUnchanged(int id, NetworkIdentity identity)
	{
		if (_publishedPipes == null || !_publishedPipes.TryGetValue(id, out var last) || last.net != identity.netId) return false;
		var t = identity.transform;
		if (!last.pos.Equals(t.position) || !last.rot.Equals(t.rotation) || !last.scale.Equals(t.localScale)) return false;
		SkippedUpdates++;
		return true;
	}
	private List<SchematicObject>? _nested;
	internal IEnumerable<SchematicObject> MovementTree()
	{
		yield return this;
		if (_nested == null) yield break;
		foreach (var nested in _nested)
			if (nested)
				foreach (var item in nested.MovementTree()) yield return item;
	}
	internal void MoveElevators()
	{
		foreach (var layout in _independentElevators.Values) layout.Rebase();
	}

	internal MapSchematic? LoadingMap;
	internal bool KeepEmbeddedTeslaGates;
	private bool _building;
	private Queue<(int Id, string Event, Player? Player)>? _pendingActions;
	internal readonly string ActionTag = "PMER.actions." + Guid.NewGuid().ToString("N");

	public CoroutineHandle RunActionsByEventId(int objectId, string eventId, Player? target = null)
	{
		if (!this || !ActionHostsByObjectId.TryGetValue(objectId, out ActionEventHostObject actionHost) ||
		    !actionHost.TryGetActions(eventId, out var actions) || actions.Count == 0)
			return default;

		if (_building)
		{
			// Stay repeats on the next physics step. Enter, Exit and button edges do not.
			if (eventId != nameof(TriggerObject.OnTriggerStay))
				(_pendingActions ??= new()).Enqueue((objectId, eventId, target));
			return default;
		}
		return actionHost.RunActions(eventId, target);
	}
	
	private bool TryGetAnimatorController(string animatorName, out RuntimeAnimatorController animatorController)
	{
		animatorController = null!;

		if (string.IsNullOrEmpty(animatorName))
			return false;

		string cacheKey = Path.GetFullPath(Path.Combine(DirectoryPath, animatorName));
		if (AnimatorCache.TryGetValue(cacheKey, out animatorController) && animatorController != null)
			return true;

		Object? animatorObject = null;
		if (animatorObject is null)
		{
			string path = Path.Combine(DirectoryPath, animatorName);

			if (!File.Exists(path))
			{
				Logger.Warn($"{gameObject.name} block of schematic should have a {animatorName} animator attached, but the file does not exist!");
				return false;
			}

			AssetBundle bundle = AssetBundle.LoadFromFile(path);
			if (!bundle) { Logger.Warn($"Cannot load animator bundle {path}"); return false; }
			AnimatorBundles[cacheKey] = bundle;
			animatorObject = bundle.LoadAllAssets().OfType<RuntimeAnimatorController>().FirstOrDefault();
		}
		
		if (animatorObject == null)
		{
			Logger.Error($"Animator {animatorName} not found!");
			return false;
		}
		
		animatorController = (RuntimeAnimatorController)animatorObject;
		AnimatorCache[cacheKey] = animatorController;
		return true;
	}

	internal static void ReleaseBundles()
    {
        foreach (var bundle in AnimatorBundles.Values.Distinct())
            if (bundle) bundle.Unload(false);
        AnimatorBundles.Clear();
        AnimatorCache.Clear();
    }

    private HashSet<GameObject>? _sleepable;
    private bool AddAnimators()
	{
		bool isAnimated = false;
		if (!_animators.IsEmpty())
		{
			isAnimated = true;
			foreach (KeyValuePair<GameObject, RuntimeAnimatorController> pair in _animators)
			{
				var animator = pair.Key.AddComponent<Animator>();
				animator.runtimeAnimatorController = pair.Value;
				if (_sleepable?.Contains(pair.Key) == true) AnimationDistance.TrackLoop(animator);
			}
		}

		AnimationCount = _animators.Count;
        _sleepable = null;
        _animators.Clear();
		return isAnimated;
	}

	private bool AddRigidbodies()
	{
		bool hasRigidbodies = false;
		foreach (KeyValuePair<int, SerializableRigidbody> dict in _rigidbodyData)
		{
			if (!ObjectFromId.TryGetValue(dict.Key, out Transform transform))
				continue;

			if (!transform.gameObject.TryGetComponent(out Rigidbody rigidbody))
				rigidbody = transform.gameObject.AddComponent<Rigidbody>();

			rigidbody.isKinematic = dict.Value.IsKinematic;
			rigidbody.useGravity = dict.Value.UseGravity;
			rigidbody.constraints = dict.Value.Constraints;
			rigidbody.mass = dict.Value.Mass;

			hasRigidbodies = true;
		}

		return hasRigidbodies;
	}

	private void LoadRigidbodyData()
	{
		_rigidbodyData.Clear();
		string rigidbodyPath = Path.Combine(DirectoryPath, $"{Name}-Rigidbodies.json");
		if (!File.Exists(rigidbodyPath))
			return;

		try
		{
			_rigidbodyData = JsonSerializer.Deserialize<Dictionary<int, SerializableRigidbody>>(File.ReadAllText(rigidbodyPath)) ?? [];
		}
		catch (Exception exception)
		{
			AllowAutoVisuals = false;
			Logger.Error($"Cannot read rigidbody data for schematic '{Name}': {exception}");
		}
	}

	private void InitCullingZones(List<SchematicBlockData> blocks)
	{
		foreach (var block in blocks)
		{
			if (block.BlockType != BlockType.CullingZone)
				continue;
			if (!block.Properties.TryGetValue("ConnectedZones", out var connectedZonesObj))
			{
				continue;
			}
			if (!ObjectFromId.TryGetValue(block.ObjectId, out var source) ||
			    !source || !source.TryGetComponent<CullingZoneObject>(out var connector))
				continue;
			foreach (var id in (List<object>)connectedZonesObj)
			{
				if (!ObjectFromId.TryGetValue(Convert.ToInt32(id), out var target) ||
				    !target || !target.TryGetComponent<CullingZoneObject>(out var zone))
				{
					continue;
				}
				connector.ConnectedZones.Add(zone);
			}
		}
	}


	private List<(int Id, ClientSideToyAnchor Anchor)>? _reusable;

	internal void Recycle()
	{
		if (_reusable == null || _building || ProjectMER.Singleton?.Config is not
		    { AutoOptimization: true, ReuseStaticToys: true }) return;
		foreach (var (id, anchor) in _reusable)
		{
			if (!anchor || !anchor.transform.IsChildOf(transform)) continue;
			StaticToyPool.Return(anchor);
			if (anchor.NetId == 0) ObjectFromId.Remove(id);
		}
		_reusable = null;
	}

	public void Destroy() { Recycle(); Destroy(gameObject); }

	private void OnDestroy()
	{
		_pendingActions?.Clear();
		Active.Remove(this);
		_inputs = null;
		_parents = null;
		_livePlan = null;
		if (_decorations != null)
		{
			IEnumerable<uint> ids = _decorations.Values;
			if (MergedVisuals > 0) ids = ids.Distinct();
			foreach (uint id in ids) ClientSideToyManager.Unregister(id);
			_decorations.Clear();
		}
		if (_buttons != null)
			foreach (var owner in _buttons) PickupEventsHandler.Release(owner);
		Timing.KillCoroutines(ActionTag);
		// Client-side toys are not children of this object. Remove their per-player
		// spawn state before destroying the schematic-owned network objects.
		foreach (var anchor in GetComponentsInChildren<ClientSideToyAnchor>(true))
			ClientSideToyManager.Unregister(anchor.NetId);

		// In case Destroy was called on SchematicObject instead of MapEditorObject.
		if (gameObject.TryGetComponent<MapEditorObject>(out var mapEditorObject))
		{
			IndicatorObject.TryDestroyIndicator(mapEditorObject);
			if (MapUtils.LoadedMaps.TryGetValue(mapEditorObject.MapName, out var loadedMap) &&
			    loadedMap.SpawnedObjects.Contains(mapEditorObject))
			{
				if (loadedMap.TryRemoveElement(mapEditorObject.Id))
					loadedMap.DestroyObject(mapEditorObject.Id);
			}
		}
		
		AnimationController.Dictionary.Remove(this);
		_rigidbodyData.Clear();
		foreach (var obj in ObjectFromId.Values.Distinct())
		{
			if (obj == null)
				continue;
			// Elevator call buttons are parented to live map objects but are owned by this schematic.
			if (obj != transform && (obj.TryGetComponent<ElevatorBinding>(out _) || obj.parent == null ||
			    obj.TryGetComponent<SchematicObject>(out _)))
				DestroyIfSpawned(obj);
		}
		foreach (var layout in _independentElevators.Values) layout.Destroy();
		_independentElevators.Clear();
		ActionHostsByObjectId.Clear();
		ActionsByObjectId.Clear();
		DestroyIfSpawned(transform);
		Schematic.OnSchematicDestroyed(new(this, Name));
	}

	private static void DestroyIfSpawned(Transform target)
	{
		// NetworkIdentity.OnDestroy may already have removed this identity.
		if (target != null && target.TryGetComponent<NetworkIdentity>(out var identity) &&
		    NetworkServer.spawned.TryGetValue(identity.netId, out var active) && active == identity)
			NetworkServer.Destroy(target.gameObject);
	}

	private Dictionary<int, SerializableRigidbody> _rigidbodyData = [];

	public Dictionary<int, Transform> ObjectFromId = [];
	public Dictionary<int, ActionEventHostObject> ActionHostsByObjectId { get; } = [];
	public Dictionary<int, Dictionary<string, List<ActionGame>>> ActionsByObjectId { get; } = [];
	public Dictionary<int, AudioPlayerSettings> AudioPlayerSettingsByObjectId { get; } = [];
	public Dictionary<string, SchematicTeleportObject> TeleportObjects { get; } = new();
	
	private readonly List<GameObject> _attachedBlocks = [];
	private readonly List<NetworkIdentity> _networkIdentities = [];
	private readonly List<AdminToyBase> _adminToyBases = [];
	private readonly Dictionary<GameObject, RuntimeAnimatorController> _animators = [];
	
	private Dictionary<int, SchematicBlockData> _blocksById = [];
	private Dictionary<int, List<SchematicBlockData>> _childrenByParentId = [];
	private HashSet<int> _schematicObjectIds = [];
	private Dictionary<string, IndependentElevatorLayout> _independentElevators = [];

	private void CompleteIndependentElevators()
	{
		foreach (var layout in _independentElevators.Values)
			layout.IsReady = layout.Controller != null;
	}

	private readonly HashSet<int> _actionTargets = new();

	private void BindCameras()
	{
		foreach (var source in _blocksById.Values)
		{
			if (source.BlockType != BlockType.CameraTransfer ||
			    !ObjectFromId.TryGetValue(source.ObjectId, out var origin) || !origin ||
			    !origin.TryGetComponent<Scp079CameraToy>(out var camera)) continue;

			var next = source;
			var seen = new HashSet<int>();
			while (next.BlockType == BlockType.CameraTransfer && seen.Add(next.ObjectId) &&
			       next.Properties.TryGetValue("TargetCamera", out var raw) && int.TryParse(raw?.ToString(), out int id) &&
			       _blocksById.TryGetValue(id, out var dest))
				next = dest;
			if (next.BlockType != BlockType.Camera || !ObjectFromId.TryGetValue(next.ObjectId, out var target) ||
			    !target || !target.TryGetComponent<Scp079CameraToy>(out var end))
			{
				Logger.Warn($"Camera transfer {source.ObjectId} in '{Name}' has a missing or cyclic target.");
				continue;
			}
			camera.gameObject.AddComponent<CameraTransferObject>().Init(camera.Camera, end.Camera);
			camera.NetworkLabel = end.NetworkLabel;
		}
	}

	private void IndexBlocks(List<SchematicBlockData> blocks, int rootId)
	{
		_blocksById = new Dictionary<int, SchematicBlockData>(blocks.Count);
		_childrenByParentId = new Dictionary<int, List<SchematicBlockData>>();
		_schematicObjectIds = [];
		foreach (SchematicBlockData block in blocks)
		{
			if (block.ObjectId == rootId || !_blocksById.TryAdd(block.ObjectId, block))
			{
				Logger.Warn($"Schematic '{Name}' contains duplicate ObjectId {block.ObjectId}; skipping block '{block.Name}'.");
				continue;
			}
			if (!_childrenByParentId.TryGetValue(block.ParentId, out List<SchematicBlockData>? children))
				_childrenByParentId.Add(block.ParentId, children = []);
			children.Add(block);
			if (ProjectMER.Singleton.Config!.ActionEnabled && ActionEventSerialization.TryReadActions(block.Properties, out var events))
				foreach (var group in events)
					foreach (var action in group.Actions)
						_actionTargets.Add(action.TargetId == 0 ? block.ObjectId : action.TargetId);
			if (block.BlockType == BlockType.Schematic)
				_schematicObjectIds.Add(block.ObjectId);
		}
	}

	private static readonly List<SchematicBlockData> NoChildren = [];
	private List<SchematicBlockData> GetChildren(int parentId) =>
		_childrenByParentId.TryGetValue(parentId, out List<SchematicBlockData>? children) ? children : NoChildren;
}
