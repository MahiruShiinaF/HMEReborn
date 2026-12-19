namespace ProjectMER.Features.Elevators;

/// <summary>Local horizontal distances and vertical clearance in world metres.</summary>
internal static class ElevatorContact
{
	internal static bool IsOnDeck(float localX, float localZ, float halfWidth, float halfDepth,
		float feetAboveDeck, bool alreadyRiding)
	{
		// Allow a short jump during a trip. Only a grounded passenger may board on departure.
		float edge = alreadyRiding ? .06f : .01f;
		return Math.Abs(localX) <= halfWidth + edge && Math.Abs(localZ) <= halfDepth + edge &&
		       feetAboveDeck >= (alreadyRiding ? -.4f : -.18f) &&
		       feetAboveDeck <= (alreadyRiding ? 1.35f : .22f);
	}

	internal static bool IntersectsDoor(float localX, float localZ, float halfWidth,
		float bottom, float top, float radius)
	{
		if (!(bottom < 2.3f && top > .03f)) return false;
		// Test the capsule's footprint against a narrow doorway, including its rounded corners.
		float dx = Math.Max(0f, Math.Abs(localX) - halfWidth);
		float dz = Math.Max(0f, Math.Abs(localZ) - .16f);
		return dx * dx + dz * dz <= radius * radius;
	}
}
