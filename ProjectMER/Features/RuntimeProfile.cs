using MEC;
using Mirror;
using UnityEngine;
namespace ProjectMER.Features;

internal static class RuntimeProfile
{
    private static CoroutineHandle _job;
    private static long _bytes, _messages, _state, _spawn;
    public static string Last { get; private set; } = "尚无采样，使用 mp profile 30";
    private static void Record(NetworkDiagnostics.MessageInfo msg)
    {
        long size = (long)msg.bytes * msg.count;
        _bytes += size;
        _messages += msg.count;
        if (msg.message is EntityStateMessage) _state += size;
        if (msg.message is SpawnMessage) _spawn += size;
    }

    internal static bool Start(int seconds)
    {
        if (_job.IsRunning) return false;
        Last = $"正在采样 {seconds} 秒";
        _job = Timing.RunCoroutine(Sample(seconds));
        return true;
    }

    private static IEnumerator<float> Sample(int seconds)
    {
        var frames = new List<double>(seconds * 150);
        double start = Time.realtimeSinceStartupAsDouble, last = start;
        int gc = GC.CollectionCount(0);
        long memory = GC.GetTotalMemory(false);
        _bytes = _messages = _state = _spawn = 0;
        NetworkDiagnostics.OutMessageEvent += Record;
        try
        {
            do
            {
                yield return Timing.WaitForOneFrame;
                double now = Time.realtimeSinceStartupAsDouble;
                frames.Add((now - last) * 1000);
                last = now;
            } while (last - start < seconds);
        }
        finally { NetworkDiagnostics.OutMessageEvent -= Record; }
        frames.Sort();
        double duration = last - start;
        double Percentile(double p) => frames[(int)Math.Ceiling(p * frames.Count)-1];
        Last = $"全服 {duration:F1}s 帧率 {frames.Count/duration:F1} 帧耗时 ms P50 {Percentile(.5):F2} P95 {Percentile(.95):F2} P99 {Percentile(.99):F2} Max {frames.Last():F2} " +
               $"GC0 {GC.CollectionCount(0)-gc} 托管内存变化 {(GC.GetTotalMemory(false)-memory)/1048576d:F2} MiB | Mirror 出站 (不含传输层) {_messages/duration:F0} 条/s {_bytes/duration/1024:F2} KiB/s 状态 {_state/duration/1024:F2} 生成 {_spawn/duration/1024:F2}";
        Logger.Info(Last);
    }

    internal static void Stop()
    {
        NetworkDiagnostics.OutMessageEvent -= Record;
        Timing.KillCoroutines(_job);
        _job = default;
    }
}
