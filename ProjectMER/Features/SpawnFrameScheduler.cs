using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace ProjectMER.Features;

internal static class SpawnFrameScheduler
{
	private static readonly SpawnFrameBudget Budget = new();

	private static int _lastFrame = -1;
    private static float _scale = 1;
    internal static float Scale
    {
        get
        {
            if (ProjectMER.Singleton?.Config?.AdaptiveSpawnBudget != true) return 1;
            int frame = Time.frameCount;
            if (frame != _lastFrame)
            {
                if (frame - _lastFrame > 10) _scale = 1;
                _lastFrame = frame;
                float ratio = Time.unscaledDeltaTime * Mathf.Clamp(LabApi.Features.Wrappers.Server.MaxTps, 10, 144);
                _scale = ratio > 1.15f ? Mathf.Max(.25f, _scale * .75f) : Mathf.Min(1, _scale + .04f);
            }
            return _scale;
        }
    }

    public static bool TryReserve(bool mapObject = false, int cost = 1)
	{
		var config = ProjectMER.Singleton?.Config;
		int limit = mapObject ? config?.MapSpawnBatchSize ?? 16 : config?.SchematicSpawnBatchSize ?? 48;
		float milliseconds = config?.SchematicSpawnFrameBudgetMs ?? 4f;
		if (float.IsNaN(milliseconds) || milliseconds <= 0f)
			milliseconds = 4f;

		milliseconds *= Scale;
        limit = Mathf.Clamp((int)(limit * Scale), 1, 512);
		long ticks = (long)(Mathf.Clamp(milliseconds, 0.1f, 20f) * Stopwatch.Frequency / 1000d);
		return Budget.TryReserve(Time.frameCount, Stopwatch.GetTimestamp(), mapObject, limit, ticks, cost);
	}

	public static async Awaitable WaitForBudgetAsync(CancellationToken cancellationToken, bool mapObject = false, int cost = 1)
	{
		do
		{
			await Awaitable.NextFrameAsync(cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
		} while (!TryReserve(mapObject, cost));
	}
}
