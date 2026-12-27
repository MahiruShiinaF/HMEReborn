using System.Threading;
using ProjectMER.Features;
using UnityEngine;

namespace ProjectMER.Performance;

// All state lives on the main thread. Nested schematics share their root's slot.
internal static class ModelSchedule
{
    private sealed class Estimate(double size, double baseline, bool prior)
    {
        internal readonly double Size = size, Baseline = baseline;
        internal readonly bool Prior = prior;
        internal double Moving = baseline, Merged;
        internal long Samples;
        internal readonly double[] Recent = new double[32];
        internal int Cursor;
        internal int Slow, Normal;
        internal bool Limited;
        internal bool Comparable(int n) => Math.Abs(Size - n) <= Size * .15;
    }

    private static readonly Dictionary<string, Estimate> Costs = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> Waiting = new();
    private static int _active, _running;
    internal static int Limited { get; private set; }

    internal static void Seed(string name, double size, double ms, bool prior, long samples = 1, double merged = 0)
    {
        if (size < 1 || ms <= 0 || Costs.Count >= 1024) return;
        if (!Costs.TryGetValue(name, out var old) || (prior && !old.Prior && !old.Limited))
            Costs[name] = new(size, ms, prior) { Samples = samples, Merged = merged };
    }

    internal static void Observe(string name, int blocks, double ms, int merged = 0)
    {
        if (blocks < 1 || ms <= 0) return;
        if (!Costs.TryGetValue(name, out var item))
        {
            Seed(name, blocks, ms, false, 1, merged);
            if (Costs.TryGetValue(name, out item)) item.Recent[item.Cursor++] = ms;
            return;
        }
        if (!item.Comparable(blocks)) return;
        item.Recent[item.Cursor++ % item.Recent.Length] = ms;
        item.Merged += (merged - item.Merged) / ++item.Samples;
        item.Moving += .2 * (ms - item.Moving);
        // Wall time includes waits. Ignore a single cold load and concurrent heavy jobs.
        if (_running > 1 || SpawnFrameScheduler.Scale < .85f) return;
        item.Slow = ms > item.Baseline * 1.6 + 25 ? item.Slow + 1 : 0;
        item.Normal = ms <= item.Baseline * 1.2 + 15 ? item.Normal + 1 : 0;
        if (!item.Limited && item.Slow >= 3)
        {
            item.Limited = true;
            Limited++;
            Logger.Warn($"[HMER] {name}: repeated slow loads, limiting concurrency.");
        }
        else if (item.Limited && item.Normal >= 3)
        {
            item.Limited = false;
            Limited--;
        }
    }

    internal static (long Samples, double Ms, double Blocks, double Merged, string Trend) Forecast(string? name)
    {
        if (name == null || !Costs.TryGetValue(name, out var e)) return (0,0,0,0,"暂无同名样本");
        int n = Math.Min(e.Cursor, e.Recent.Length);
        string trend = "本轮样本 " + n + " / 3";
        if (n >= 3)
        {
            var values = new double[n];
            Array.Copy(e.Recent, values, n);
            Array.Sort(values);
            trend = $"P95 {values[(int)Math.Ceiling(.95*n)-1]:F1} · 峰值 {values[n-1]:F1} ms";
        }
        return (e.Samples, e.Moving, e.Size, e.Merged, trend);
    }

    internal static string? History(string? name) =>
        name != null && Costs.TryGetValue(name, out var item)
            ? $"{item.Moving:F1} ms  ·  {(item.Limited ? "限流" : "正常调度")}" : null;

    private static int Weight(string name, int blocks)
    {
        if (Costs.TryGetValue(name, out var item) && item.Comparable(blocks))
        {
            if (item.Limited || item.Moving >= 400) return 2;
            if (item.Moving >= 80) return 1;
        }
        return blocks >= 2000 ? 2 : blocks >= 256 ? 1 : 0;
    }

    internal sealed class Slot(int weight) : IDisposable
    {
        public void Dispose() { _active -= weight; _running--; }
    }

    internal static async Awaitable<Slot?> Enter(string name, int blocks, CancellationToken token)
    {
        int weight = Weight(name, blocks);
        if (weight == 0) return null;
        var node = Waiting.AddLast(name);
        try
        {
            while (Waiting.First != node || (_active != 0 &&
                (_active + weight > 2 || SpawnFrameScheduler.Scale < .7f)))
                await Awaitable.NextFrameAsync(token);
            token.ThrowIfCancellationRequested();
            _active += weight;
            _running++;
            return new Slot(weight);
        }
        finally { Waiting.Remove(node); }
    }

    internal static void Clear() { Costs.Clear(); Limited = 0; }
}
