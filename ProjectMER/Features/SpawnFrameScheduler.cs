using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace ProjectMER.Features;

internal static class SpawnFrameScheduler
{
	private static readonly SpawnFrameBudget Budget = new();

	private static int _lastFrame = -1;
    private static float _scale = 1;
    private static int _sampleFrame = -1;
    private static float _capacity = 1;

    internal static float Capacity(int online, int backlog) =>
        Mathf.Clamp(1f / (1f + Mathf.Max(0, online - 12) / 80f + Mathf.Min(1, backlog / 24000f)), .5f, 1f);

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
                if (_sampleFrame < 0 || frame < _sampleFrame || frame - _sampleFrame >= 15)
                {
                    _sampleFrame = frame;
                    int online = 0;
                    foreach (var p in LabApi.Features.Wrappers.Player.ReadyList)
                        if (p != null && !p.IsDestroyed && !p.IsDummy && !p.IsNpc) online++;
                    _capacity = Capacity(online, ClientSideToys.ClientSideToyManager.Backlog);
                }
                float ratio = Time.unscaledDeltaTime * Mathf.Clamp(LabApi.Features.Wrappers.Server.MaxTps, 10, 144);
                _scale = ratio > 1.15f ? Mathf.Max(.25f, _scale * .75f) : Mathf.Min(1, _scale + .04f);
            }
            return ProjectMER.Singleton.Config.AutoOptimization ? Mathf.Max(.2f, _scale * _capacity) : _scale;
        }
    }

    public static bool TryReserve(bool mapObject = false, int cost = 1, long predictedTicks = 0)
	{
		var config = ProjectMER.Singleton?.Config;
		int limit = mapObject ? config?.MapSpawnBatchSize ?? 16 : config?.SchematicSpawnBatchSize ?? 48;
		float milliseconds = config?.SchematicSpawnFrameBudgetMs ?? 4f;
		if (float.IsNaN(milliseconds) || milliseconds <= 0f)
			milliseconds = 4f;

		milliseconds *= Scale;
        limit = Mathf.Clamp((int)(limit * Scale), 1, 512);
		long ticks = (long)(Mathf.Clamp(milliseconds, 0.1f, 20f) * Stopwatch.Frequency / 1000d);
		return Budget.TryReserve(Time.frameCount, Stopwatch.GetTimestamp(), mapObject, limit, ticks, cost, predictedTicks);
	}

	public static async Awaitable WaitForBudgetAsync(CancellationToken cancellationToken, bool mapObject = false, int cost = 1, long predictedTicks = 0)
	{
		do
		{
			await Awaitable.NextFrameAsync(cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
		} while (!TryReserve(mapObject, cost, predictedTicks));
	}
}
