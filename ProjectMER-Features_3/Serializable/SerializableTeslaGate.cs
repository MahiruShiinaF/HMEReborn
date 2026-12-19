using LabApi.Features.Wrappers;
using Mirror;
using ProjectMER.Features.Extensions;
using UnityEngine;

namespace ProjectMER.Features.Serializable;

public sealed class SerializableTeslaGate : SerializableObject
{
	public string Prefab { get; set; } = "Tesla Gate Rework";
	private string? _previousPrefab;
	public override bool RequiresReloading => base.RequiresReloading || Prefab != _previousPrefab;

	private static GameObject Resolve(string? model)
	{
		var prefab = model == "Tesla Gate" ? PrefabManager.FindNative("Tesla Gate") : PrefabManager.TeslaGate;
		if (!prefab && model == "Tesla Gate")
		{
			Logger.Warn("Legacy Tesla Gate unavailable, using Rework.");
			prefab = PrefabManager.TeslaGate;
		}
		if (prefab == null)
			throw new InvalidOperationException("Tesla Gate Rework prefab unavailable.");

		return prefab;
	}

	internal static GameObject Create(string? model = null) => GameObject.Instantiate(Resolve(model));

	public override GameObject SpawnOrUpdateObject(Room? room = null, GameObject? instance = null)
	{
		var prefab = Resolve(Prefab);
		if (instance == null)
			instance = GameObject.Instantiate(prefab);
		else if (instance.GetComponent<NetworkIdentity>().assetId != prefab.GetComponent<NetworkIdentity>().assetId)
		{
			NetworkServer.Destroy(instance);
			instance = GameObject.Instantiate(prefab);
		}
		else
			NetworkServer.UnSpawn(instance);

		new ModelPose(prefab.transform).Apply(instance.transform, room.GetAbsolutePosition(Position),
			room.GetAbsoluteRotation(Rotation), Scale);
		TeslaRooms.Place(instance.GetComponent<TeslaGate>());
		NetworkServer.Spawn(instance);
		_previousPrefab = Prefab;
		_prevIndex = Index;
		return instance;
	}
}
