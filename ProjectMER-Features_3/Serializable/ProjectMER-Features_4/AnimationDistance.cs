using AdminToys;
using LabApi.Features.Wrappers;
using MEC;
using UnityEngine;

namespace ProjectMER.Features;

internal static class AnimationDistance
{
    private static readonly Queue<(AdminToyBase toy, float interval)> Queue = new();
    private static CoroutineHandle _loop;
    internal static int Count => Queue.Count;

    internal static void Track(AdminToyBase toy)
    {
        if (ProjectMER.Singleton.Config!.FarAnimationHz <= 0) return;
        Queue.Enqueue((toy, toy.syncInterval));
        if (!_loop.IsRunning) _loop = Timing.RunCoroutine(Run());
    }

    private static IEnumerator<float> Run()
    {
        while (Queue.Count > 0)
        {
            yield return Timing.WaitForOneFrame;
            int batch = Math.Min(128, (Queue.Count + 14) / 15);
            int hz = Mathf.Clamp(ProjectMER.Singleton?.Config?.FarAnimationHz ?? 0, 0, 60);
            for (int i = 0; i < batch; i++)
            {
                var item = Queue.Dequeue();
                if (!item.toy) continue;
                var pos = item.toy.transform.position;
                bool near = hz == 0;
                foreach (var player in Player.ReadyList)
                {
                    if (player.IsDestroyed || player.IsNpc || player.IsDummy) continue;
                    if (!player.IsAlive || (player.Position - pos).sqrMagnitude < 3600f)
                    {
                        near = true;
                        break;
                    }
                }
                item.toy.syncInterval = near ? item.interval : Mathf.Max(item.interval, 1f / hz);
                Queue.Enqueue(item);
            }
        }
    }

    internal static void Clear()
    {
        Timing.KillCoroutines(_loop);
        foreach (var item in Queue) if (item.toy) item.toy.syncInterval = item.interval;
        Queue.Clear();
        _loop = default;
    }
}
