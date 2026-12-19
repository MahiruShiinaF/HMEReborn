using HarmonyLib;
using LabApi.Features.Wrappers;
using MapGeneration;
using Mirror;
using UnityEngine;

namespace ProjectMER.Features;

// LabAPI 2 beta 2 indexes every gate, but its secondary index allows one gate per room.
// Preserve the native representative while still letting LabAPI construct each wrapper.
[HarmonyPatch(typeof(Tesla), MethodType.Constructor, typeof(TeslaGate))]
internal static class TeslaRooms
{
	private static readonly Dictionary<RoomIdentifier, Tesla> ByRoom =
		(Dictionary<RoomIdentifier, Tesla>)AccessTools.Property(typeof(Tesla), "TeslaByRoom").GetValue(null);
	private static readonly HashSet<TeslaGate> Owned = new();

	internal static void Place(TeslaGate gate)
	{
		RoomIdentifier next = Room.TryGetRoomAtPosition(gate.transform.position, out var room) && room.Base
			? room.Base : Room.List.First(r => r.Base && r.Name == RoomName.SzExterior).Base;
		if (Owned.Add(gate) && Owned.Count == 1)
			TeslaGate.OnRemoved += Removed;
		var previous = gate.Room;
		if (previous == next) return;
		gate.Room = next;
		if (!Tesla.Dictionary.TryGetValue(gate, out var wrapper)) return; // Start has not run yet.
		if (previous && ByRoom.TryGetValue(previous, out var old) && old == wrapper)
		{
			ByRoom.Remove(previous);
			Restore(previous);
		}
		if (!ByRoom.ContainsKey(next)) ByRoom.Add(next, wrapper);
	}

	[HarmonyPrefix]
	private static void BeforeRegister(TeslaGate __0, out Tesla? __state)
	{
		__state = null;
		if (Owned.Count == 0 || !__0.Room || !ByRoom.TryGetValue(__0.Room, out var current)) return;
		if (!Owned.Contains(__0) && !Owned.Contains(current.Base)) return;
		// The constructor calls Add on both dictionaries. Only free the room slot for this call.
		__state = current;
		ByRoom.Remove(__0.Room);
	}

	[HarmonyFinalizer]
	private static void AfterRegister(TeslaGate __0, Tesla? __state, Exception? __exception)
	{
		if (__state != null && (Owned.Contains(__0) || __exception != null))
			ByRoom[__0.Room] = __state;
	}

	private static void Restore(RoomIdentifier room)
	{
		if (!room || ByRoom.ContainsKey(room)) return;
		Tesla? candidate = null;
		foreach (var entry in Tesla.Dictionary)
		{
			if (!entry.Key || entry.Key.Room != room || entry.Value.Base != entry.Key) continue;
			candidate = entry.Value;
			if (!Owned.Contains(entry.Key)) break;
		}
		if (candidate != null) ByRoom.Add(room, candidate);
	}

	private static void Removed(TeslaGate gate)
	{
		// LabAPI removes the room key unconditionally, including for a secondary instance.
		Owned.Remove(gate);
		Restore(gate.Room);
		if (Owned.Count == 0) TeslaGate.OnRemoved -= Removed;
	}

	internal static void DestroyOwned()
	{
		// Unity dispatches OnDestroy at frame end. Keep the removal handler until then.
		foreach (var gate in Owned.ToArray())
			if (gate) NetworkServer.Destroy(gate.gameObject);
	}
}
