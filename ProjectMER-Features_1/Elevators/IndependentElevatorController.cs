using AdminToys;
using MEC;
using Mirror;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProjectMER.Features.Elevators;

/// <summary>
/// Runtime adapter that moves a single networked primitive carrier using the deterministic elevator
/// state machine. This experimental path does not bind to an <see cref="Interactables.Interobjects.ElevatorChamber"/>
/// and does not use native elevator door groups.
/// </summary>
public sealed class IndependentElevatorController
{
	private const float UpdateIntervalSeconds = 0.1f;
	private static CoroutineHandle _updateCoroutine;
	private static bool _isUpdating;
	private static readonly HashSet<IndependentElevatorController> Active = new();
	private static readonly List<IndependentElevatorController> TickSnapshot = new();
	private static int _instanceNumber;
	private float _lastTickTime;
	private bool _disposed;
	private float _worldX;
	private float _worldZ;
	private ElevatorPassengers? _passengers;
	private readonly record struct DoorPanel(Transform Panel, Vector3 Closed, int Level, float Travel);
	private readonly List<DoorPanel> _panels = [];
	private float _lastDoorFraction;

	internal void BindDoorPanel(Transform panel, int level, float travel)
	{
		if (!panel.TryGetComponent<PrimitiveObjectToy>(out var toy) || toy.NetworkPrimitiveType != PrimitiveToyType.Cube)
			return;
		toy.NetworkIsStatic = false;
		toy.syncInterval = UpdateIntervalSeconds;
		_panels.Add(new DoorPanel(panel, panel.localPosition, level, travel));
	}

	private void ApplyDoors(int previousFloor)
	{
		float fraction = StateMachine.DoorOpenFraction;
		if (_lastDoorFraction == fraction && StateMachine.CurrentFloor == previousFloor) return;
		_lastDoorFraction = fraction;
		foreach (var part in _panels)
		{
			if (!part.Panel) continue;
			if (part.Level >= 0 && part.Level != previousFloor && part.Level != StateMachine.CurrentFloor) continue;
			float offset = part.Level < 0 || part.Level == StateMachine.CurrentFloor ? fraction * part.Travel : 0f;
			part.Panel.localPosition = part.Closed + Vector3.right * offset;
		}
	}

	public int PassengerCount => _passengers?.Count ?? 0;
	public bool IsDoorBlocked { get; private set; }

	internal void BindPassengers(Transform cabin, Transform[] landings, Transform[] cabinDoors)
	{
		_passengers?.Release();
		_passengers = new ElevatorPassengers(Carrier.transform, cabin, landings, cabinDoors);
	}

	internal bool Rebase(Vector3 position, Quaternion rotation, float[] heights)
	{
		if (_disposed || !Carrier || !StateMachine.Rebase(heights)) return false;
		_worldX = position.x;
		_worldZ = position.z;
		position.y = StateMachine.PositionY;
		MoveCarrier(position, rotation);
		return true;
	}

	private IndependentElevatorController(string id, Vector3 position, Quaternion rotation, float[] floorHeights,
		int initialFloor, float speed, bool visible)
	{
		Id = id;
		OwnedBySchematic = !visible;
		_worldX = position.x;
		_worldZ = position.z;
		StateMachine = new IndependentElevatorStateMachine(
			floorHeights,
			initialFloor,
			speed,
			doorCloseSeconds: 0.25f,
			doorOpenSeconds: 0.25f,
			doorDwellSeconds: 0.5f);

		PrimitiveObjectToy toy = Object.Instantiate(PrefabManager.PrimitiveObject);
		toy.name = $"MER_IndependentElevator_{id}";
		position.y = floorHeights[initialFloor];
		toy.transform.SetPositionAndRotation(position, rotation);
		toy.NetworkPosition = position;
		toy.transform.localScale = visible ? Vector3.one * 2f : Vector3.one;
		toy.NetworkPrimitiveType = PrimitiveToyType.Cube;
		toy.NetworkMaterialColor = new Color(0.15f, 0.8f, 1f, 1f);
		toy.NetworkPrimitiveFlags = visible ? PrimitiveFlags.Visible : PrimitiveFlags.None;
		toy.NetworkIsStatic = false;
		toy.NetworkMovementSmoothing = byte.MaxValue;
		toy.syncInterval = UpdateIntervalSeconds;
		try
		{
			NetworkServer.Spawn(toy.gameObject);
			if (toy.netId == 0 || !NetworkServer.spawned.ContainsKey(toy.netId))
				throw new InvalidOperationException("The elevator carrier was not registered by Mirror.");
		}
		catch
		{
			if (toy.netId != 0 && NetworkServer.spawned.ContainsKey(toy.netId))
				NetworkServer.Destroy(toy.gameObject);
			else
				Object.Destroy(toy.gameObject);
			throw;
		}
		Carrier = toy;
	}

	/// <summary>Gets the caller-supplied identifier.</summary>
	public string Id { get; }

	internal bool OwnedBySchematic { get; }

	/// <summary>Gets the deterministic elevator state machine.</summary>
	public IndependentElevatorStateMachine StateMachine { get; }

	/// <summary>Gets the networked primitive carrier used by this experimental adapter.</summary>
	public PrimitiveObjectToy Carrier { get; }

	/// <summary>Creates and registers a test elevator at the requested world X/Z position.</summary>
	public static bool TryCreate(string id, float worldX, float worldZ, IReadOnlyList<float> floorHeights, float speed,
		out IndependentElevatorController? controller, out string error) =>
		TryCreateInternal(id, new Vector3(worldX, 0f, worldZ), Quaternion.identity, floorHeights, 0, speed,
			visible: true, out controller, out error);

	internal static bool TryCreateForSchematic(string id, Transform owner, Vector3 cabinPosition, Quaternion cabinRotation,
		IReadOnlyList<float> floorHeights, int initialFloor, float speed,
		out IndependentElevatorController? controller, out string error)
	{
		controller = null;
		if (!owner || !IsValidId(id))
		{
			error = "Invalid elevator ID or schematic owner.";
			return false;
		}

		// Every spawn of the same schematic owns its own elevator. Reserve room for the suffix.
		string prefix = id.Length > 32 ? id.Substring(0, 32) : id;
		string registeredId;
		do
		{
			registeredId = $"{prefix}-mer-{unchecked(++_instanceNumber):x8}";
		}
		while (Instances.ContainsKey(registeredId));

		return TryCreateInternal(registeredId, cabinPosition, cabinRotation, floorHeights, initialFloor, speed,
			visible: false, out controller, out error);
	}

	private static bool TryCreateInternal(string id, Vector3 cabinPosition, Quaternion cabinRotation,
		IReadOnlyList<float> floorHeights, int initialFloor, float speed, bool visible,
		out IndependentElevatorController? controller, out string error)
	{
		controller = null;
		if (!IsValidId(id))
		{
			error = "ID must be 1-48 ASCII letters, digits, hyphens or underscores.";
			return false;
		}

		if (Instances.ContainsKey(id))
		{
			error = $"Elevator '{id}' already exists.";
			return false;
		}

		if (!IsFinite(cabinPosition.x) || !IsFinite(cabinPosition.z) || (visible && (Math.Abs(cabinPosition.x) > 1000f || Math.Abs(cabinPosition.z) > 1000f)))
		{
			error = "Invalid world X or Z for the elevator.";
			return false;
		}

		if (floorHeights == null || floorHeights.Count is < 2 or > 64)
		{
			error = "A test elevator must have between 2 and 64 floor heights.";
			return false;
		}

		if (initialFloor < 0 || initialFloor >= floorHeights.Count)
		{
			error = "Initial floor is outside the defined stops.";
			return false;
		}

		if (!IsFinite(speed) || speed <= 0f || speed > 50f)
		{
			error = "Speed must be finite, greater than zero, and no more than 50 world units per second.";
			return false;
		}

		float[] heights = new float[floorHeights.Count];
		for (int i = 0; i < heights.Length; i++)
		{
			float height = floorHeights[i];
			if (!IsFinite(height) || (visible && (height < -1000f || height > 1000f)))
			{
				error = $"Floor height at index {i} must be finite and within -1000..1000.";
				return false;
			}
			heights[i] = height;
		}

		try
		{
			controller = new IndependentElevatorController(id, cabinPosition, cabinRotation, heights, initialFloor, speed, visible);
			Instances.Add(id, controller);
			error = string.Empty;
			return true;
		}
		catch (Exception exception)
		{
			error = $"Could not create test elevator: {exception.Message}";
			return false;
		}
	}

	/// <summary>Looks up an existing test elevator.</summary>
	public static bool TryGet(string id, out IndependentElevatorController? controller) =>
		Instances.TryGetValue(id, out controller);

	/// <summary>Requests a destination floor and starts a low-frequency update loop when needed.</summary>
	public bool RequestFloor(int floor)
	{
		if (_disposed || !Carrier || !StateMachine.RequestFloor(floor))
			return false;

		EnsureUpdating();
		return true;
	}

	/// <summary>Destroys a registered elevator and its networked carrier.</summary>
	public static bool Remove(string id)
	{
		if (!Instances.Remove(id, out IndependentElevatorController? controller))
			return false;

		controller._disposed = true;
		controller._passengers?.Release();
		controller.IsDoorBlocked = false;
		Active.Remove(controller);
		if (controller.Carrier != null)
			NetworkServer.Destroy(controller.Carrier.gameObject);
		return true;
	}

	/// <summary>Destroys every registered test elevator, such as during plugin shutdown.</summary>
	public static void Clear()
	{
		foreach (string id in Instances.Keys.ToArray())
			Remove(id);
		if (_isUpdating)
			Timing.KillCoroutines(_updateCoroutine);
		_isUpdating = false;
		Active.Clear();
		TickSnapshot.Clear();
	}

	private static readonly Dictionary<string, IndependentElevatorController> Instances = new(StringComparer.OrdinalIgnoreCase);

	private void EnsureUpdating()
	{
		if (!StateMachine.NeedsTick || !Active.Add(this))
			return;

		_lastTickTime = Time.realtimeSinceStartup;
		if (_isUpdating)
			return;

		_isUpdating = true;
		_updateCoroutine = Timing.RunCoroutine(UpdateWhileActive());
	}

	private static IEnumerator<float> UpdateWhileActive()
	{
		try
		{
			while (Active.Count > 0)
			{
				yield return Timing.WaitForSeconds(UpdateIntervalSeconds);
				float now = Time.realtimeSinceStartup;
				TickSnapshot.AddRange(Active);
				foreach (var elevator in TickSnapshot)
				{
					if (elevator._disposed) continue;
					try
					{
						if (!elevator.Carrier)
						{
							Remove(elevator.Id);
							continue;
						}
						elevator.Tick(now);
						if (!elevator.StateMachine.NeedsTick)
							Active.Remove(elevator);
					}
					catch (Exception exception)
					{
						Logger.Error($"Independent elevator '{elevator.Id}' stopped: {exception}");
						Remove(elevator.Id);
					}
				}
				TickSnapshot.Clear();
			}
		}
		finally
		{
			TickSnapshot.Clear();
			_isUpdating = false;
		}
	}

	private void Tick(float now)
	{
		int previousFloor = StateMachine.CurrentFloor;
		float previousY = StateMachine.PositionY;
		bool wasMoving = StateMachine.State == IndependentElevatorState.Moving;
		IsDoorBlocked = !wasMoving && _passengers?.Blocked(StateMachine.CurrentFloor) == true;
		StateMachine.TickWithDoorSensor(Math.Max(0f, now - _lastTickTime), IsDoorBlocked);
		_lastTickTime = now;
		ApplyDoors(previousFloor);

		bool moved = StateMachine.PositionY != previousY;
		bool moving = StateMachine.State == IndependentElevatorState.Moving;
		if (!wasMoving && (moving || moved)) _passengers?.Board();
		if (moved)
			MoveCarrier(new Vector3(_worldX, StateMachine.PositionY, _worldZ), Carrier.transform.rotation);
		if (!moving) _passengers?.Release();
	}

	private void MoveCarrier(Vector3 position, Quaternion rotation)
	{
		_passengers?.PrepareMove(position, rotation);
		Carrier.transform.SetPositionAndRotation(position, rotation);
		Carrier.NetworkPosition = position;
		_passengers?.ApplyMove();
	}

	private static bool IsValidId(string id)
	{
		if (string.IsNullOrWhiteSpace(id) || id.Length > 48)
			return false;

		foreach (char character in id)
		{
			if (!(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
				return false;
		}

		return true;
	}

	private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
