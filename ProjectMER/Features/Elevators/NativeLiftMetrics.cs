using System.Diagnostics;
using MEC;
using Mirror;
using PlayerRoles.FirstPersonControl.NetworkMessages;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

// Collection is opt-in. There is no network subscriber or frame allocation while off.
internal static class NativeLiftMetrics
{
    private static CoroutineHandle _job;
    private static readonly Dictionary<uint,LiftProfile> Ids = new();
    private static readonly List<string> Completed = new();
    internal static void Attach(NativeLiftRuntime lift)
    {
        if (!Collecting || lift.Profile != null) return;
        var profile = lift.Profile = new LiftProfile($"{lift.PerformanceKey}:{lift.Control.Id}", lift.Sleeping);
        foreach (uint id in lift.NetworkIds()) Ids[id] = profile;
    }
    internal static void Detach(NativeLiftRuntime lift)
    {
        if (lift.Profile == null) return;
        Completed.Add(lift.Profile.Report());
        foreach (uint id in lift.NetworkIds()) Ids.Remove(id);
        lift.Profile = null;
    }
    internal static bool Collecting { get; private set; }
    private static long _calls, _ticks, _checks, _carry, _recoveries, _idle;
    private static long _poses, _poseBytes, _stateBytes, _overrides, _overrideBytes;
    internal static string Last { get; private set; } = "电梯尚无采样，使用 mp perf elevator profile 30";
    internal static long BeginCapture() => Collecting ? Stopwatch.GetTimestamp() : 0;
    internal static void EndCapture(long started, int checks)
    {
        if (started == 0 || !Collecting) return;
        _calls++;
        _checks += checks;
        _ticks += Stopwatch.GetTimestamp()-started;
    }
    internal static void Carry(bool recovery)
    {
        if (!Collecting) return;
        _carry++;
        if (recovery) _recoveries++;
    }
    internal static void Idle() { if (Collecting) _idle++; }
    private static void Record(NetworkDiagnostics.MessageInfo info)
    {
        long bytes = (long)info.bytes * info.count;
        if (info.message is SpawnMessage pose && Ids.TryGetValue(pose.netId,out var owner))
        {
            owner.Bytes += bytes;
            _poses += info.count;
            _poseBytes += bytes;
        }
        else if (info.message is EntityStateMessage state && Ids.TryGetValue(state.netId,out var source))
        {
            source.Bytes += bytes;
            _stateBytes += bytes;
        }
        else if (info.message is FpcPositionOverrideMessage)
        {
            _overrides += info.count;
            _overrideBytes += bytes;
        }
    }
    internal static string Inventory() => string.Join("\n",NativeLiftInstance.Runtimes.Select(r => r.Describe()));
    internal static bool Start(int seconds)
    {
        if (Collecting || seconds is < 1 or > 1800) return false;
        Ids.Clear();
        Completed.Clear();
        _calls = _ticks = _checks = _carry = _recoveries = _idle = 0;
        _poses = _poseBytes = _stateBytes = _overrides = _overrideBytes = 0;
        Collecting = true;
        foreach (var runtime in NativeLiftInstance.Runtimes) Attach(runtime);
        NetworkDiagnostics.OutMessageEvent += Record;
        Last = $"正在采样 {seconds} 秒，起始电梯网络对象 {Ids.Count}";
        _job = Timing.RunCoroutine(Sample(seconds));
        return true;
    }
    private static IEnumerator<float> Sample(int seconds)
    {
        double start = Time.realtimeSinceStartupAsDouble;
        int gc = GC.CollectionCount(0);
        long memory = GC.GetTotalMemory(false);
        do { yield return Timing.WaitForOneFrame; }
        while (Time.realtimeSinceStartupAsDouble-start < seconds);
        double duration = Time.realtimeSinceStartupAsDouble-start;
        Last = $"电梯 {duration:F1}s 检测 {_calls} 次 候选 {_checks} 次 检测总耗时 {_ticks*1000d/Stopwatch.Frequency:F3} ms " +
            $"位置写入 {_carry} 异常恢复 {_recoveries} 空闲跳过 {_idle} | 物件位姿 {_poses} 条 {_poseBytes/1024d:F2} KiB " +
            $"状态 {_stateBytes/1024d:F2} KiB 全服位置覆盖 {_overrides} 条 {_overrideBytes/1024d:F2} KiB | GC0 {GC.CollectionCount(0)-gc} 托管内存变化 {(GC.GetTotalMemory(false)-memory)/1048576d:F2} MiB";
        foreach (var runtime in NativeLiftInstance.Runtimes) Detach(runtime);
        if (Completed.Count > 0) Last += "\n" + string.Join("\n", Completed);
        Logger.Info(Last);
        Finish();
    }
    private static void Finish()
    {
        if (Collecting)
            foreach (var runtime in NativeLiftInstance.Runtimes) runtime.Profile = null;
        Completed.Clear();
        Collecting = false;
        NetworkDiagnostics.OutMessageEvent -= Record;
        Ids.Clear();
    }
    internal static void Stop()
    {
        if (Collecting) Last += "，采样已取消";
        Finish();
        Timing.KillCoroutines(_job);
        _job = default;
    }
}
