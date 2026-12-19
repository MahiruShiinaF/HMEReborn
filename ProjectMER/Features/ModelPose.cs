using UnityEngine;

namespace ProjectMER.Features;

// Studio15 centres preview roots but preserves their model axes and scale.
// Capture the source prefab, never a transform which was already placed or dragged.
internal readonly struct ModelPose
{
	internal readonly Quaternion Rotation;
	private readonly Vector3 _scale;

	internal ModelPose(Transform source)
	{
		Rotation = source.localRotation;
		_scale = source.localScale;
	}

	internal void Apply(Transform target, Vector3 position, Quaternion rotation, Vector3 scale)
	{
		target.SetLocalPositionAndRotation(position, rotation * Rotation);
		target.localScale = Vector3.Scale(ToModelAxes(scale), _scale);
	}

	// Older schematics can have children attached to a model. They use the outer
	// Studio transform, not the preview mesh's local axes or import scale.
	internal Transform ChildSpace(Transform model, Vector3 authoredScale)
	{
		if (_scale == Vector3.one && Rotation == Quaternion.identity) return model;
		static float Reciprocal(float v) => v == 0f ? 1f : 1f / v;
		var axes = new GameObject("MER.ChildSpace").transform;
		axes.SetParent(model, false);
		var uniform = authoredScale.x == authoredScale.y && authoredScale.y == authoredScale.z;
		var applied = uniform ? _scale : Vector3.Scale(ToModelAxes(authoredScale), _scale);
		var inverse = new Vector3(Reciprocal(applied.x), Reciprocal(applied.y), Reciprocal(applied.z));
		// Inverse scale must precede inverse rotation when the axes differ.
		if (inverse.x != inverse.y || inverse.y != inverse.z)
		{
			axes.localScale = inverse;
			var child = new GameObject("MER.ChildAxes").transform;
			child.SetParent(axes, false);
			axes = child;
			inverse = Vector3.one;
		}
		axes.localRotation = Quaternion.Inverse(Rotation);
		axes.localScale = uniform ? inverse : Vector3.Scale(inverse, authoredScale);
		return axes;
	}

	private Vector3 ToModelAxes(Vector3 scale)
	{
		if (scale.x == scale.y && scale.y == scale.z) return scale;
		// Project S onto each rotated axis. Exact for axis permutations (including both
		// Tesla models). A single network TRS cannot carry shear for oblique meshes.
		float Axis(Vector3 v) => Vector3.Dot(v, Vector3.Scale(v, scale));
		return new Vector3(Axis(Rotation * Vector3.right), Axis(Rotation * Vector3.up),
			Axis(Rotation * Vector3.forward));
	}

	internal Vector3 AuthoredScale(Vector3 scale)
	{
		var v = new Vector3(scale.x / _scale.x, scale.y / _scale.y, scale.z / _scale.z);
		var inverse = Quaternion.Inverse(Rotation);
		float Axis(Vector3 axis) => Vector3.Dot(axis, Vector3.Scale(axis, v));
		return new Vector3(Axis(inverse * Vector3.right), Axis(inverse * Vector3.up),
			Axis(inverse * Vector3.forward));
	}
}
