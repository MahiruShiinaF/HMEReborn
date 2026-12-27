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
}
