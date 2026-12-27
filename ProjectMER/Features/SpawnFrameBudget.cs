namespace ProjectMER.Features;

/// <summary>Cooperative budget shared by all active async spawns on the server thread.</summary>
internal sealed class SpawnFrameBudget
{
	private int _frame;
	private int _mapObjects;
	private int _schematicBlocks;
	private long _frameStartedAt;

	public bool TryReserve(int frame, long timestamp, bool mapObject, int limit, long budgetTicks, int cost = 1, long predictedTicks = 0)
	{
		if (frame != _frame || (_mapObjects == 0 && _schematicBlocks == 0))
		{
			_frame = frame;
			_frameStartedAt = timestamp;
			_mapObjects = 0;
			_schematicBlocks = 0;
		}

		// Oversized prefabs may start on an empty frame, otherwise they could starve.
		if ((_mapObjects != 0 || _schematicBlocks != 0) &&
		    timestamp - _frameStartedAt >= budgetTicks - predictedTicks)
			return false;

		if (mapObject)
		{
			if (_mapObjects >= limit)
				return false;
			_mapObjects++;
		}
		else
		{
			if (_schematicBlocks >= limit)
				return false;
			_schematicBlocks += cost;
		}
		return true;
	}
}
