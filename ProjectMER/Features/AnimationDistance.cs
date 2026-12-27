using AdminToys;
using LabApi.Features.Wrappers;
using MEC;
using UnityEngine;

namespace ProjectMER.Features;

internal static class AnimationDistance
{
    private static readonly Queue<(AdminToyBase toy, float interval)> Queue = new();
    private sealed class Loop(Animator animator)
    {
        internal readonly Animator Animator = animator;
        internal float Since = -1;
        internal bool Sleeping;
        internal void Update(bool far, float now)
        {
            if (!far)
            {
                Since = -1;
                if (Sleeping && Animator && Animator.speed == 0) Animator.speed = 1;
                Sleeping = false;
                return;
            }
            if (Since < 0) Since = now;
            if (Sleeping || now - Since < 3 || !Animator.isActiveAndEnabled || Animator.speed != 1) return;
            Animator.speed = 0;
            Sleeping = true;
        }
    }

    private static readonly Dictionary<AdminToyBase, Loop> Loops = [];
    internal static void TrackLoop(Animator animator)
    {
        if (ProjectMER.Singleton.Config is not { AutoOptimization: true, SleepDecorativeAnimations: true, FarAnimationHz: > 0 }
            || !animator.TryGetComponent<AdminToyBase>(out var toy) || animator.applyRootMotion) return;
        var clips = animator.runtimeAnimatorController.animationClips;
        if (clips.Length == 1 && clips[0] && clips[0].isLooping && clips[0].events.Length == 0 &&
            animator.parameterCount == 0 && animator.layerCount == 1)
            Loops[toy] = new Loop(animator);
    }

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
            if (hz > 0 && ProjectMER.Singleton?.Config?.AutoOptimization == true)
                hz = Mathf.Max(1, Mathf.RoundToInt(hz * SpawnFrameScheduler.Scale));
            for (int i = 0; i < batch; i++)
            {
                var item = Queue.Dequeue();
                if (!item.toy) { Loops.Remove(item.toy!); continue; }
                var pos = item.toy.transform.position;
                bool near = hz == 0;
                Loops.TryGetValue(item.toy, out var loop);
                bool far = !near && loop != null && ProjectMER.Singleton?.Config is
                    { AutoOptimization: true, SleepDecorativeAnimations: true };
                foreach (var player in Player.ReadyList)
                {
                    if (player == null || player.IsDestroyed || player.IsNpc || player.IsDummy) continue;
                    bool full = !player.IsAlive || player.RoleBase is not PlayerRoles.FirstPersonControl.IFpcRole ||
                        player.Role is PlayerRoles.RoleTypeId.Filmmaker or PlayerRoles.RoleTypeId.Overwatch or PlayerRoles.RoleTypeId.Scp079;
                    float d = full ? 0 : (player.Position - pos).sqrMagnitude;
                    if (d < (loop?.Sleeping == true ? 100 * 100 : 120 * 120)) far = false;
                    if (d < 3600f)
                    {
                        near = true;
                        break;
                    }
                }
                if (loop != null && loop.Animator) loop.Update(far, Time.unscaledTime);
                item.toy.syncInterval = near ? item.interval : Mathf.Max(item.interval, 1f / hz);
                Queue.Enqueue(item);
            }
        }
    }

    internal static void Clear()
    {
        Timing.KillCoroutines(_loop);
        foreach (var item in Queue) if (item.toy) item.toy.syncInterval = item.interval;
        foreach (var loop in Loops.Values) loop.Update(false, 0);
        Loops.Clear();
        Queue.Clear();
        _loop = default;
    }
}
