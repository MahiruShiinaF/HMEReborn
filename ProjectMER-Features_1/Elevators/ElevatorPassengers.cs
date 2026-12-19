using AdminToys;
using Player = LabApi.Features.Wrappers.Player;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

/// <summary>Tracks feet on the authored cabin deck. Never parents a player or changes their role/physics.</summary>
internal sealed class ElevatorPassengers
{
	private readonly record struct Rider(Player Player, IFpcRole Role);
	private readonly record struct Move(Player Player, Vector3 Destination);

	// An overlapping pair of lifts must not move the same character twice.
	private static readonly HashSet<Player> Riding = [];
	private readonly List<Rider> _riders = [];
	private readonly List<Move> _moves = [];
	private readonly Transform[] _landings;
	private readonly Transform[] _cabinDoors;
	private readonly List<PrimitiveObjectToy> _decks = [];
	private readonly Transform _carrier;

	internal int Count => _riders.Count;

	internal ElevatorPassengers(Transform carrier, Transform cabin, Transform[] landings, Transform[] cabinDoors)
	{
		_carrier = carrier;
		_landings = landings;
		_cabinDoors = cabinDoors;
		foreach (var toy in cabin.GetComponentsInChildren<PrimitiveObjectToy>())
		{
			// Only actual collidable slabs below or at the cabin origin, never the roof or loose landings.
			var deck = toy.transform;
			var size = deck.lossyScale;
			if (toy.NetworkPrimitiveType == PrimitiveToyType.Cube &&
			    (toy.NetworkPrimitiveFlags & PrimitiveFlags.Collidable) != 0 &&
			    Mathf.Abs(deck.up.y) > .999f && Mathf.Abs(size.y) <= .55f &&
			    Mathf.Abs(size.x) >= .3f && Mathf.Abs(size.z) >= .3f && deck.position.y <= cabin.position.y + .15f)
				_decks.Add(toy);
		}
	}

	internal static bool TryGetBody(Player player, out Bounds bounds)
	{
		bounds = default;
		if (player == null || player.IsDestroyed || !player.IsAlive || player.RoleBase is not IFpcRole role ||
		    player.IsNoclipEnabled) return false;
		var capsule = role.FpcModule.CharController;
		if (!capsule) return false;
		bounds = capsule.bounds;
		if (bounds.size.y <= 0f && player.IsDummy)
		{
			// Some server-only dummies disable their motor and expose an empty collider AABB.
			var size = new Vector3(2f * capsule.radius, capsule.height, 2f * capsule.radius);
			bounds = new Bounds(capsule.transform.TransformPoint(capsule.center), Vector3.Scale(size, capsule.transform.lossyScale));
		}
		return bounds.size.y > 0f;
	}

	private bool OnDeck(Bounds body, bool riding, out float gap)
	{
		gap = 0f;
		foreach (var toy in _decks)
		{
			if (!toy || !toy.gameObject.activeInHierarchy || (toy.NetworkPrimitiveFlags & PrimitiveFlags.Collidable) == 0) continue;
			Transform deck = toy.transform;
			Vector3 local = Quaternion.Inverse(deck.rotation) * (body.center - deck.position);
			Vector3 size = deck.lossyScale;
			gap = body.min.y - deck.position.y - Mathf.Abs(size.y) * .5f;
			if (ElevatorContact.IsOnDeck(local.x, local.z, Mathf.Abs(size.x) * .5f, Mathf.Abs(size.z) * .5f, gap, riding))
				return true;
		}
		return false;
	}

	private bool AtDoor(Transform door, Bounds body)
	{
		if (!door) return false;
		Vector3 center = door.position;
		Vector3 local = Quaternion.Inverse(door.rotation) * (body.center - center);
		// Landing anchors can be authored at the sill or the centre of a door.
		// A deck at another stop must never redefine the height of this doorway.
		float sill = center.y;
		if (_decks.Count > 0 && _decks[0])
		{
			float deckY = _decks[0].transform.position.y;
			if (center.y - deckY is >= -.3f and <= 1.6f) sill = deckY;
		}
		float radius = Mathf.Max(body.extents.x, body.extents.z);
		float width = Mathf.Clamp(Mathf.Abs(door.lossyScale.x), .5f, 4f);
		return ElevatorContact.IntersectsDoor(local.x, local.z, width, body.min.y - sill, body.max.y - sill, radius);
	}

	internal bool Blocked(int level)
	{
		foreach (var player in Player.ReadyList)
		{
			if (!TryGetBody(player, out var body)) continue;
			if (AtDoor(_landings[level], body)) return true;
			foreach (var door in _cabinDoors)
				if (AtDoor(door, body)) return true;
		}
		return false;
	}

	internal void Board()
	{
		if (_decks.Count == 0) return;
		foreach (var player in Player.ReadyList)
		{
			if (TryGetBody(player, out var body) && OnDeck(body, false, out _) &&
			    player.RoleBase is IFpcRole role && Riding.Add(player))
				_riders.Add(new Rider(player, role));
		}
	}

	// Capture positions before moving any colliders. Carry the current local offset, not the
	// boarding position, so passengers can walk around and step off without being pulled back.
	internal void PrepareMove(Vector3 destination, Quaternion rotation)
	{
		_moves.Clear();
		if (_riders.Count == 0) return;
		Quaternion turn = rotation * Quaternion.Inverse(_carrier.rotation);
		for (int i = _riders.Count - 1; i >= 0; --i)
		{
			var rider = _riders[i];
			var player = rider.Player;
			if (!TryGetBody(player, out var body) || !ReferenceEquals(player.RoleBase, rider.Role) ||
			    !OnDeck(body, true, out float gap))
			{
				Riding.Remove(player);
				_riders.RemoveAt(i);
				continue;
			}
			Vector3 target = destination + turn * (player.Position - _carrier.position);
			if (gap < -.02f) target.y -= gap;
			_moves.Add(new Move(player, target));
		}
	}

	internal void ApplyMove()
	{
		foreach (var move in _moves)
		{
			try
			{
				if (!move.Player.IsDestroyed && (move.Player.Position - move.Destination).sqrMagnitude > .000001f)
					move.Player.Position = move.Destination;
			}
			catch (Exception e) { Logger.Warn($"Failed to carry elevator passenger: {e.Message}"); }
		}
		_moves.Clear();
	}

	internal void Release()
	{
		foreach (var rider in _riders) Riding.Remove(rider.Player);
		_riders.Clear();
		_moves.Clear();
	}
}
