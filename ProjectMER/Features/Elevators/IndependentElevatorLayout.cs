using System.Globalization;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

internal enum ElevatorBindingRole
{
	Cabin,
	Landing,
	CabinButton,
	LandingButton,
	Call,
	CabinDoor,
}

/// <summary>Resolves elevator bindings within one spawned schematic.</summary>
internal sealed class IndependentElevatorLayout
{
	private readonly record struct Part(SchematicBlockData Block, ElevatorBindingRole Role, int Level);
	private readonly string _id;
	private readonly Part _cabin;
	private readonly Part[] _landings;
	private readonly int[] _cabinDoors;
	private readonly List<(int Id, int Level, float Travel)> _panels = [];
	private readonly int _initialFloor;
	private SchematicObject? _owner;
	private readonly float _speed;
	private bool _creationAttempted;

	internal IndependentElevatorController? Controller { get; private set; }
	internal bool IsReady
	{
		get;
		set
		{
			if (value && !field && _owner && Controller != null)
			{
				var objects = _owner!.ObjectFromId;
				if (!objects.TryGetValue(_cabin.Block.ObjectId, out var cabin) || !cabin ||
				    _landings.Any(part => !objects.TryGetValue(part.Block.ObjectId, out var door) || !door))
				{
					Logger.Warn($"Independent elevator '{_id}' is missing its cabin or a landing.");
					Destroy();
					return;
				}
				Controller.BindPassengers(cabin, _landings.Select(part => objects[part.Block.ObjectId]).ToArray(),
					_cabinDoors.Where(objects.ContainsKey).Select(id => objects[id]).ToArray());
				foreach (var panel in _panels)
					if (objects.TryGetValue(panel.Id, out var panelTransform) && panelTransform)
						Controller.BindDoorPanel(panelTransform, panel.Level, panel.Travel);
				_panels.Clear();
				_owner = null;
			}
			field = value;
		}
	}

	private IndependentElevatorLayout(string id, Part cabin, Part[] landings, int initialFloor, float speed, int[] cabinDoors)
	{
		_id = id;
		_cabin = cabin;
		_cabinDoors = cabinDoors;
		_landings = landings;
		_initialFloor = initialFloor;
		_speed = speed;
	}

	internal static string? GetId(SchematicBlockData block) =>
		block.Properties?.TryGetValue("IndependentId", out object value) == true && value != null &&
		Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } id ? id : null;

	internal static bool TryReadRole(Dictionary<string, object>? properties, out ElevatorBindingRole role)
	{
		role = default;
		return properties?.TryGetValue("Mode", out object value) == true && value is string name &&
		       Enum.TryParse(name, true, out role) && string.Equals(name, role.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	internal static bool TryReadLevel(Dictionary<string, object>? properties, out int level)
	{
		level = -1;
		return properties?.TryGetValue("Level", out object value) != true ||
		       int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer,
			       CultureInfo.InvariantCulture, out level);
	}

	internal static Dictionary<string, IndependentElevatorLayout> Index(IEnumerable<SchematicBlockData> blocks,
		IReadOnlyDictionary<int, SchematicBlockData> byId, int schematicRootId, string schematicName)
	{
		var result = new Dictionary<string, IndependentElevatorLayout>(StringComparer.OrdinalIgnoreCase);
		foreach (var group in blocks.Where(block => block.BlockType == BlockType.ElevatorBinding)
			         .Select(block => (Block: block, Id: GetId(block))).Where(item => item.Id != null)
			         .GroupBy(item => item.Id!, StringComparer.OrdinalIgnoreCase))
		{
			if (TryMake(group.Key, group.Select(item => item.Block), byId, schematicRootId, out var layout, out string error))
				result.Add(group.Key, layout!);
			else
				Logger.Warn($"Independent elevator '{group.Key}' in schematic '{schematicName}' was skipped: {error}");
		}
		// DoorTravel is an opt-in local X offset on a Cube directly beneath Landing or CabinDoor.
		// Other children (especially the landing platform) stay fixed.
		if (result.Count > 0)
		{
			foreach (var block in byId.Values)
			{
				if (block.BlockType != BlockType.Primitive || block.Properties == null ||
				    !block.Properties.TryGetValue("DoorTravel", out var raw) || !string.IsNullOrEmpty(block.AnimatorName) ||
				    !byId.TryGetValue(block.ParentId, out var anchor) || anchor.BlockType != BlockType.ElevatorBinding ||
				    GetId(anchor) is not string id || !result.TryGetValue(id, out var layout) ||
				    !TryReadRole(anchor.Properties, out var role) || role is not (ElevatorBindingRole.CabinDoor or ElevatorBindingRole.Landing) ||
				    !TryReadLevel(anchor.Properties, out int level)) continue;
				if (!float.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
					    CultureInfo.InvariantCulture, out float distance) || !(Math.Abs(distance) is > 0f and <= 8f))
				{
					Logger.Warn($"Ignored invalid DoorTravel on '{block.Name}' in '{schematicName}'.");
					continue;
				}
				layout._panels.Add((block.ObjectId, level, distance));
			}
		}
		return result;
	}

	private static bool TryMake(string id, IEnumerable<SchematicBlockData> blocks,
		IReadOnlyDictionary<int, SchematicBlockData> byId, int schematicRootId,
		out IndependentElevatorLayout? layout, out string error)
	{
		layout = null;
		if (id.Length > 48 || id.Any(character => character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
		{
			error = "IndependentId must be 1–48 ASCII letters, digits, hyphens or underscores.";
			return false;
		}

		var parts = new List<Part>();
		foreach (var block in blocks)
		{
			if (!TryReadRole(block.Properties, out var role) || !TryReadLevel(block.Properties, out int level))
			{
				error = $"'{block.Name}' has an invalid Mode or Level.";
				return false;
			}
			if (role == ElevatorBindingRole.CabinDoor && level != -1)
			{
				error = $"'{block.Name}' is a CabinDoor and cannot specify a Level.";
				return false;
			}
			parts.Add(new Part(block, role, level));
		}

		var cabins = parts.Where(part => part.Role == ElevatorBindingRole.Cabin).ToArray();
		if (cabins.Length != 1)
		{
			error = $"exactly one Cabin is required (found {cabins.Length}).";
			return false;
		}

		var cabin = cabins[0];
		int parentId = cabin.Block.ParentId;
		if (parts.Any(part => part.Block.ParentId != parentId) ||
		    !HasStaticParents(parentId, byId, schematicRootId))
		{
			error = "Cabin, landings and buttons must share a parent under the Schematic or an Empty group.";
			return false;
		}

		Part[] landings = parts.Where(part => part.Role == ElevatorBindingRole.Landing).OrderBy(part => part.Level).ToArray();
		if (landings.Length is < 2 or > 64 || landings.Where((part, index) => part.Level != index).Any())
		{
			error = "provide one Landing for every consecutive Level starting at 0 (2–64 floors).";
			return false;
		}

		int initialFloor = cabin.Level == -1 ? 0 : cabin.Level;
		if (initialFloor < 0 || initialFloor >= landings.Length)
		{
			error = $"Cabin Level {cabin.Level} is out of range.";
			return false;
		}

		foreach (Part part in parts)
		{
			if (part.Role is ElevatorBindingRole.Call or ElevatorBindingRole.CabinButton or ElevatorBindingRole.LandingButton &&
			    (part.Level < 0 || part.Level >= landings.Length))
			{
				error = $"'{part.Block.Name}' requires a Level from 0 to {landings.Length - 1}.";
				return false;
			}
		}

		float speed = 2f;
		if (cabin.Block.Properties.TryGetValue("Speed", out object speedValue) &&
		    (!float.TryParse(Convert.ToString(speedValue, CultureInfo.InvariantCulture), NumberStyles.Float,
			    CultureInfo.InvariantCulture, out speed) || !(speed > 0f && speed <= 50f)))
		{
			error = "Cabin Speed must be greater than 0 and at most 50 world units per second.";
			return false;
		}

		layout = new IndependentElevatorLayout(id, cabin, landings, initialFloor, speed,
			parts.Where(part => part.Role == ElevatorBindingRole.CabinDoor).Select(part => part.Block.ObjectId).ToArray());
		error = string.Empty;
		return true;
	}

	private static bool HasStaticParents(int id, IReadOnlyDictionary<int, SchematicBlockData> byId, int rootId)
	{
		var visited = new HashSet<int>();
		while (id != rootId)
		{
			if (!visited.Add(id) || !byId.TryGetValue(id, out var parent) ||
			    parent.BlockType != BlockType.Empty || !string.IsNullOrEmpty(parent.AnimatorName)) return false;
			id = parent.ParentId;
		}
		return true;
	}

	internal bool TryCreateController(SchematicObject owner, Transform parent)
	{
		if (_creationAttempted) return Controller != null;
		_creationAttempted = true;
		Vector3 cabinPosition = parent.TransformPoint(_cabin.Block.Position);
		Quaternion cabinRotation = parent.rotation * Quaternion.Euler(_cabin.Block.Rotation);
		float startDoorY = parent.TransformPoint(_landings[_initialFloor].Block.Position).y;
		float[] heights = _landings.Select(part => cabinPosition.y + (parent.TransformPoint(part.Block.Position).y - startDoorY)).ToArray();
		float[] ordered = heights.OrderBy(height => height).ToArray();
		for (int i = 1; i < ordered.Length; i++)
		{
			if (Math.Abs(ordered[i] - ordered[i - 1]) > 0.001f) continue;
			Logger.Warn($"Independent elevator '{_id}' in schematic '{owner.Name}' has two landings at the same height.");
			return false;
		}

		if (!IndependentElevatorController.TryCreateForSchematic(_id, owner.transform, cabinPosition, cabinRotation,
			    heights, _initialFloor, _speed, out var controller, out string error))
		{
			Logger.Warn($"Independent elevator '{_id}' in schematic '{owner.Name}' could not start: {error}");
			return false;
		}

		_owner = owner;
		_parent = parent;
		_worldHeights = heights;
		Controller = controller;
		return true;
	}

	private Transform? _parent;
	private float[] _worldHeights = [];
	internal void Rebase()
	{
		if (!_parent || Controller == null) return;
		var parent = _parent!;
		var cabin = parent.TransformPoint(_cabin.Block.Position);
		float origin = parent.TransformPoint(_landings[_initialFloor].Block.Position).y;
		for (int i = 0; i < _landings.Length; i++)
			_worldHeights[i] = cabin.y + (parent.TransformPoint(_landings[i].Block.Position).y - origin);
		if (!Controller.Rebase(cabin, parent.rotation * Quaternion.Euler(_cabin.Block.Rotation), _worldHeights))
			Logger.Warn($"Elevator '{_id}' retained its previous position: invalid transformed landing heights.");
	}

	internal void Destroy()
	{
		IsReady = false;
		_owner = null;
		if (Controller != null) IndependentElevatorController.Remove(Controller.Id);
		Controller = null;
	}
}
