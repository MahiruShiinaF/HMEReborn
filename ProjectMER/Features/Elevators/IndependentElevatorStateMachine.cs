namespace ProjectMER.Features.Elevators;

/// <summary>
/// Runtime phase of an independently controlled elevator.
/// </summary>
public enum IndependentElevatorState
{
	/// <summary>The elevator is stopped with its doors closed and has no work.</summary>
	Idle,

	/// <summary>The doors are closing before the next trip.</summary>
	ClosingDoors,

	/// <summary>The cabin is travelling between floors.</summary>
	Moving,

	/// <summary>The cabin has arrived and the doors are opening.</summary>
	OpeningDoors,

	/// <summary>The doors are open during the configured dwell time.</summary>
	DoorsOpen,
}

/// <summary>
/// A deterministic, engine-independent elevator state machine.
/// Call <see cref="Tick(float)"/> from the owning runtime while <see cref="NeedsTick"/> is true,
/// and apply <see cref="PositionY"/> to the cabin transform. It has no Unity, Mirror, or LabAPI dependency.
/// </summary>
public sealed class IndependentElevatorStateMachine
{
	private const float TimeEpsilon = 0.000001f;
	private readonly float[] _floorHeights;
	private readonly Queue<int> _requests = new();
	private readonly HashSet<int> _queuedFloors = new();
	private readonly float _speed;
	private readonly float _doorCloseSeconds;
	private readonly float _doorOpenSeconds;
	private readonly float _doorDwellSeconds;

	private int? _activeFloor;
	private float _phaseDuration;
	private float _phaseRemaining;
	private float _doorStart;
	private float _moveStartY;
	private float _moveDuration;
	private float _moveElapsed;

	/// <summary>
	/// Creates an elevator with ordered floor heights. Floor identifiers are zero-based indexes into
	/// <paramref name="floorHeights"/>; the heights may be ascending or descending.
	/// </summary>
	/// <param name="floorHeights">World-space cabin Y positions, one per served floor.</param>
	/// <param name="initialFloor">The floor at which the cabin starts.</param>
	/// <param name="speed">Cabin travel speed in world units per second; must be positive.</param>
	/// <param name="doorCloseSeconds">Seconds to close the doors before travel.</param>
	/// <param name="doorOpenSeconds">Seconds to open the doors after arrival.</param>
	/// <param name="doorDwellSeconds">How long doors remain open before closing when no new request arrives.</param>
	public IndependentElevatorStateMachine(
		IReadOnlyList<float> floorHeights,
		int initialFloor,
		float speed,
		float doorCloseSeconds,
		float doorOpenSeconds,
		float doorDwellSeconds)
	{
		if (floorHeights is null)
			throw new ArgumentNullException(nameof(floorHeights));
		if (floorHeights.Count == 0)
			throw new ArgumentException("At least one floor is required.", nameof(floorHeights));
		if (initialFloor < 0 || initialFloor >= floorHeights.Count)
			throw new ArgumentOutOfRangeException(nameof(initialFloor));
		if (!IsFinite(speed) || speed <= 0f)
			throw new ArgumentOutOfRangeException(nameof(speed), "Travel speed must be finite and positive.");
		ValidateDuration(doorCloseSeconds, nameof(doorCloseSeconds));
		ValidateDuration(doorOpenSeconds, nameof(doorOpenSeconds));
		ValidateDuration(doorDwellSeconds, nameof(doorDwellSeconds));

		_floorHeights = new float[floorHeights.Count];
		for (int i = 0; i < floorHeights.Count; i++)
		{
			if (!IsFinite(floorHeights[i]))
				throw new ArgumentException($"Floor height at index {i} is not finite.", nameof(floorHeights));
			_floorHeights[i] = floorHeights[i];
		}

		_speed = speed;
		_doorCloseSeconds = doorCloseSeconds;
		_doorOpenSeconds = doorOpenSeconds;
		_doorDwellSeconds = doorDwellSeconds;
		CurrentFloor = initialFloor;
		PositionY = _floorHeights[initialFloor];
		State = IndependentElevatorState.Idle;
	}

	/// <summary>The current state-machine phase.</summary>
	public IndependentElevatorState State { get; private set; }

	/// <summary>The last floor reached by the cabin.</summary>
	public int CurrentFloor { get; private set; }

	/// <summary>The floor currently being served or moved toward, if any.</summary>
	public int? TargetFloor => _activeFloor ?? (_requests.Count > 0 ? _requests.Peek() : null);

	/// <summary>The cabin's current world-space Y coordinate.</summary>
	public float PositionY { get; private set; }

	/// <summary>True while the runtime should keep ticking this machine.</summary>
	public bool NeedsTick => State != IndependentElevatorState.Idle;

	/// <summary>True when the cabin is stopped, doors are closed, and no requests remain.</summary>
	public bool IsIdle => State == IndependentElevatorState.Idle && _requests.Count == 0 && !_activeFloor.HasValue;

	/// <summary>Number of unserved queued floor requests, excluding the active trip.</summary>
	public int QueuedRequestCount => _requests.Count;

	/// <summary>
	/// Normalized travel progress for the active trip (0 to 1). Returns zero outside movement.
	/// </summary>
	public float Progress => State == IndependentElevatorState.Moving
		? Clamp01(_moveDuration <= TimeEpsilon ? 1f : _moveElapsed / _moveDuration)
		: 0f;

	/// <summary>
	/// Normalized progress through the current timed phase (0 to 1). Returns one in untimed idle.
	/// </summary>
	public float PhaseProgress => State == IndependentElevatorState.Idle
		? 1f
		: Clamp01(_phaseDuration <= TimeEpsilon ? 1f : 1f - (_phaseRemaining / _phaseDuration));

	/// <summary>Door travel, including reversals while closing and starts from a closed idle car.</summary>
	public float DoorOpenFraction => State switch
	{
		IndependentElevatorState.OpeningDoors => _doorStart + (1f - _doorStart) * PhaseProgress,
		IndependentElevatorState.DoorsOpen => 1f,
		IndependentElevatorState.ClosingDoors => _doorStart * (1f - PhaseProgress),
		_ => 0f
	};

	/// <summary>
	/// Adds a floor request. Requests for a floor already active or waiting are ignored, so repeated
	/// button presses cannot create duplicate trips. Returns true only when a new request was accepted.
	/// </summary>
	public bool RequestFloor(int floor)
	{
		if (floor < 0 || floor >= _floorHeights.Length)
			return false;

		if (State == IndependentElevatorState.DoorsOpen && floor == CurrentFloor)
		{
			// A call at the floor being served is already satisfied. Let the open door dwell again.
			SetPhase(IndependentElevatorState.DoorsOpen, _doorDwellSeconds);
			return false;
		}

		if (_activeFloor == floor || _queuedFloors.Contains(floor))
			return false;

		// While the car is still at this landing, reopen from the current door position.
		// Enqueuing this call behind another destination would cause an unwanted return trip.
		if (floor == CurrentFloor && State is IndependentElevatorState.Idle or IndependentElevatorState.ClosingDoors)
		{
			_activeFloor = floor;
			SetPhase(IndependentElevatorState.OpeningDoors, _doorOpenSeconds);
			return true;
		}

		_requests.Enqueue(floor);
		_queuedFloors.Add(floor);
		if (State == IndependentElevatorState.Idle)
			SetPhase(IndependentElevatorState.ClosingDoors, _doorCloseSeconds);

		return true;
	}

	/// <summary>
	/// Cancels a waiting request. The active trip cannot be cancelled. Returns whether a queued request
	/// was removed.
	/// </summary>
	public bool CancelFloor(int floor)
	{
		if (!_queuedFloors.Remove(floor))
			return false;

		Queue<int> retained = new(_requests.Count);
		while (_requests.Count > 0)
		{
			int queuedFloor = _requests.Dequeue();
			if (queuedFloor != floor)
				retained.Enqueue(queuedFloor);
		}

		while (retained.Count > 0)
			_requests.Enqueue(retained.Dequeue());

		return true;
	}

	/// <summary>
	/// Advances the state machine by elapsed seconds. Large deltas may carry through multiple phases,
	/// keeping the final position and phase deterministic.
	/// </summary>
	public void Tick(float deltaTime) => Advance(deltaTime, false, false);

	// The runtime samples one doorway per update. Never depart a second floor using the
	// previous floor's sample, even if an overloaded server supplied a very large delta.
	internal void TickWithDoorSensor(float deltaTime, bool blocked) => Advance(deltaTime, blocked, true);

	private void Advance(float deltaTime, bool blocked, bool stopOnArrival)
	{
		if (!IsFinite(deltaTime) || deltaTime < 0f)
			return;

		float remaining = deltaTime;
		int transitionBudget = _floorHeights.Length > (int.MaxValue - 8) / 5
			? int.MaxValue
			: (_floorHeights.Length * 5) + 8;
		for (int transitions = 0; transitions < transitionBudget; transitions++)
		{
			switch (State)
			{
				case IndependentElevatorState.Idle:
					return;

				case IndependentElevatorState.ClosingDoors:
					if (blocked)
					{
						// Reopen before dequeuing. Do not consume the stale remainder of this tick.
						_activeFloor = CurrentFloor;
						SetPhase(IndependentElevatorState.OpeningDoors, _doorOpenSeconds);
						return;
					}
					if (!ConsumePhase(ref remaining))
						return;
					StartNextTrip();
					break;

				case IndependentElevatorState.Moving:
					if (!ConsumeMovement(ref remaining))
						return;
					ArriveAtTarget();
					if (stopOnArrival) return;
					break;

				case IndependentElevatorState.OpeningDoors:
					if (!ConsumePhase(ref remaining))
						return;
					SetPhase(IndependentElevatorState.DoorsOpen, _doorDwellSeconds);
					break;

				case IndependentElevatorState.DoorsOpen:
					if (blocked)
					{
						SetPhase(IndependentElevatorState.DoorsOpen, _doorDwellSeconds);
						return;
					}
					if (!ConsumePhase(ref remaining))
						return;
					_activeFloor = null;
					SetPhase(IndependentElevatorState.ClosingDoors, _doorCloseSeconds);
					break;

				default:
					throw new InvalidOperationException($"Unknown elevator state: {State}.");
			}
		}
	}

	/// <summary>Returns a copy of the floors waiting behind the active trip.</summary>
	public IReadOnlyList<int> GetQueuedFloors() => _requests.ToArray();

	private bool ConsumePhase(ref float remaining)
	{
		if (_phaseRemaining > remaining + TimeEpsilon)
		{
			_phaseRemaining -= remaining;
			_phaseRemaining = Math.Max(0f, _phaseRemaining);
			remaining = 0f;
			return false;
		}

		remaining = Math.Max(0f, remaining - _phaseRemaining);
		_phaseRemaining = 0f;
		return true;
	}

	private bool ConsumeMovement(ref float remaining)
	{
		float left = Math.Max(0f, _moveDuration - _moveElapsed);
		if (left > remaining + TimeEpsilon)
		{
			_moveElapsed += remaining;
			_phaseRemaining = Math.Max(0f, _moveDuration - _moveElapsed);
			remaining = 0f;
			UpdatePosition();
			return false;
		}

		_moveElapsed = _moveDuration;
		_phaseRemaining = 0f;
		remaining = Math.Max(0f, remaining - left);
		UpdatePosition();
		return true;
	}

	private void StartNextTrip()
	{
		if (_requests.Count == 0)
		{
			_activeFloor = null;
			State = IndependentElevatorState.Idle;
			_phaseDuration = 0f;
			_phaseRemaining = 0f;
			return;
		}

		_activeFloor = _requests.Dequeue();
		_queuedFloors.Remove(_activeFloor.Value);
		int destination = _activeFloor.Value;
		if (destination == CurrentFloor)
		{
			SetPhase(IndependentElevatorState.OpeningDoors, _doorOpenSeconds);
			return;
		}

		_moveStartY = PositionY;
		_moveElapsed = 0f;
		_moveDuration = Math.Abs(_floorHeights[destination] - _moveStartY) / _speed;
		_phaseDuration = _moveDuration;
		_phaseRemaining = _moveDuration;
		State = IndependentElevatorState.Moving;
		UpdatePosition();
	}

	private void ArriveAtTarget()
	{
		if (!_activeFloor.HasValue)
			throw new InvalidOperationException("The elevator reached a destination without an active floor.");

		CurrentFloor = _activeFloor.Value;
		PositionY = _floorHeights[CurrentFloor];
		SetPhase(IndependentElevatorState.OpeningDoors, _doorOpenSeconds);
	}

	private void UpdatePosition()
	{
		if (!_activeFloor.HasValue)
			return;

		float destinationY = _floorHeights[_activeFloor.Value];
		float progress = _moveDuration <= TimeEpsilon ? 1f : Clamp01(_moveElapsed / _moveDuration);
		PositionY = _moveStartY + (destinationY - _moveStartY) * progress;
	}

	private void SetPhase(IndependentElevatorState state, float duration)
	{
		_doorStart = DoorOpenFraction;
		State = state;
		_phaseDuration = duration;
		_phaseRemaining = duration;
	}

	private static void ValidateDuration(float value, string parameterName)
	{
		if (!IsFinite(value) || value < 0f)
			throw new ArgumentOutOfRangeException(parameterName, "Duration must be finite and non-negative.");
	}

	internal bool Rebase(float[] heights)
	{
		if (heights.Length != _floorHeights.Length) return false;
		for (int i = 0; i < heights.Length; i++)
		{
			if (!IsFinite(heights[i]) || Math.Abs(heights[i]) > 1000f) return false;
			for (int j = 0; j < i; j++)
				if (Math.Abs(heights[i] - heights[j]) <= .001f) return false;
		}
		float fraction = Progress;
		Array.Copy(heights, _floorHeights, heights.Length);
		PositionY = heights[CurrentFloor];
		if (State == IndependentElevatorState.Moving && _activeFloor is int destination)
		{
			_moveStartY = PositionY;
			float distance = heights[destination] - PositionY;
			_phaseDuration = _moveDuration = Math.Abs(distance) / _speed;
			_moveElapsed = fraction * _moveDuration;
			_phaseRemaining = _moveDuration - _moveElapsed;
			PositionY += distance * fraction;
		}
		return true;
	}

	private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
	private static float Clamp01(float value) => Math.Max(0f, Math.Min(1f, value));
}
