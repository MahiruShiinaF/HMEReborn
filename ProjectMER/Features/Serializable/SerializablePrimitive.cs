
using AdminToys;
using LabApi.Features.Wrappers;
using Mirror;
using ProjectMER.Features.Extensions;
using UnityEngine;
using PrimitiveObjectToy = AdminToys.PrimitiveObjectToy;

namespace ProjectMER.Features.Serializable;

public class SerializablePrimitive : SerializableObject
{
	/// <summary>
	/// Gets or sets the <see cref="UnityEngine.PrimitiveType"/>.
	/// </summary>
	public PrimitiveToyType PrimitiveType { get; set; } = PrimitiveToyType.Cube;

	/// <summary>
	/// Gets or sets the <see cref="SerializablePrimitive"/>'s color.
	/// </summary>
	public string Color { get; set; } = "#FF0000";

	/// <summary>HDR color gain for vanilla primitive toys, 0 to 16. Does not spawn a light.</summary>
	public float EmissionIntensity { get; set; }

	internal static Color Emissive(Color color, float intensity)
	{
		if (!(intensity > 0f) || float.IsInfinity(intensity)) return color;
		float gain = 1f + Mathf.Min(intensity, 16f);
		return new Color(color.r * gain, color.g * gain, color.b * gain, color.a);
	}

	/// <summary>
	/// Gets or sets the <see cref="SerializablePrimitive"/>'s flags.
	/// </summary>
	public PrimitiveFlags PrimitiveFlags { get; set; } = (PrimitiveFlags)3;

	public override GameObject SpawnOrUpdateObject(Room? room = null, GameObject? instance = null)
	{
		PrimitiveObjectToy primitive = instance == null ? UnityEngine.Object.Instantiate(PrefabManager.PrimitiveObject) : instance.GetComponent<PrimitiveObjectToy>();
		Vector3 position = room.GetAbsolutePosition(Position);
		Quaternion rotation = room.GetAbsoluteRotation(Rotation);
		_prevIndex = Index;

		primitive.transform.SetPositionAndRotation(position, rotation);
		primitive.transform.localScale = Scale;
		primitive.NetworkMovementSmoothing = 60;

		primitive.NetworkMaterialColor = Emissive(Color.GetColorFromString(), EmissionIntensity);
		primitive.NetworkPrimitiveType = PrimitiveType;
		primitive.NetworkPrimitiveFlags = PrimitiveFlags;

		if (instance == null)
			NetworkServer.Spawn(primitive.gameObject);

		Objects.PlaneCollision.Apply(primitive);
		return primitive.gameObject;
	}
}
