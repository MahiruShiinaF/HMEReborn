using System.Diagnostics;
using MEC;
using Mirror;
using UnityEngine;
using ProjectMER.Configs;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Serializable.Schematics;
using Sample = ProjectMER.Performance.CostDatabase.Sample;

namespace ProjectMER.Performance;

internal static class PrefabCosts
{
    internal sealed class Profile(string key)
    {
        internal readonly string Key = key;
        internal double EstimateUs;
        internal int Count, Pending;
        internal double SumUs;
        internal long PredictedTicks => (long)(EstimateUs * Stopwatch.Frequency / 1_000_000);

        internal void Observe(long start)
        {
            double us = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
            if (++Count == 1) return; // Exclude cold Unity initialization and JIT.
            Pending++;
            SumUs += us;
            EstimateUs = EstimateUs == 0 ? us : EstimateUs * .8 + Math.Min(us, EstimateUs * 4) * .2;
        }
    }

    private static readonly Dictionary<string, Profile> Profiles = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (int Objects, int Colliders, int Behaviours)> Structures = new();
    private static readonly List<Component> Scratch = new();

    // Inspect the template once, never the live object's mutable component tree.
    internal static void Inspect(string name, GameObject prefab)
    {
        if (!ProjectMER.Singleton.Config!.AutoOptimization || Structures.ContainsKey(name)) return;
        prefab.GetComponentsInChildren(true, Scratch);
        int objects = 0, colliders = 0, behaviours = 0;
        foreach (var component in Scratch)
        {
            if (component is Transform) objects++;
            else if (component is Collider) colliders++;
            else if (component is NetworkBehaviour) behaviours++;
        }
        Scratch.Clear();
        Structures.Add(name, (objects, colliders, behaviours));
    }

    internal static void ResetStructures() => Structures.Clear();

    internal static string Details() => string.Join("\n", Profiles.Values.Where(p => p.Count > 0)
        .OrderByDescending(p => p.EstimateUs * p.Count).Take(8).Select(p =>
        {
            string structure = Structures.TryGetValue(p.Key, out var s)
                ? $" | 模板节点 {s.Objects} 碰撞 {s.Colliders} 网络组件 {s.Behaviours}" : "";
            return $"{p.Key}: {p.Count} 次，预计 {p.EstimateUs / 1000:F3} ms/次{structure}";
        }));

    private static readonly Dictionary<string, CostDatabase.Model> Models = new(StringComparer.Ordinal);

    internal static void RecordModel(string name, int blocks, int auto, int merged, bool hit, double ms)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 180) return;
        ModelSchedule.Observe(name, blocks, ms, merged);
        AddModel(name, new(1, blocks, auto, merged, hit ? 1 : 0, ms));
    }

    private static void AddModel(string name, CostDatabase.Model sample)
    {
        if (Models.TryGetValue(name, out var current)) Models[name] = current.Plus(sample);
        else if (Models.Count < 1024) Models.Add(name, sample);
    }

    private static CoroutineHandle _loop;
    private static CostDatabase? _db;
    private static bool _offline;
    private static string _status = "内存";
    internal static string Report => _status;

    internal static Profile? For(SchematicBlockData block)
    {
        if (ProjectMER.Singleton.Config?.AutoOptimization != true) return null;
        string? key = block.BlockType switch
        {
            BlockType.NativePrefab when block.Properties?.TryGetValue("Prefab", out var name) == true => name as string,
            BlockType.Door => "MER:Door",
            BlockType.NativeLift => ElevatorPerformanceOptimization.Profile(block) ?? "MER:NativeLift",
            BlockType.Locker => "MER:Locker",
            BlockType.TeslaGate => "MER:TeslaGate",
            BlockType.Workstation => "MER:Workstation",
            _ => null
        };
        if (key == null || string.IsNullOrWhiteSpace(key) || key.Length > 180) return null;
        if (Profiles.TryGetValue(key, out var profile)) return profile;
        return Profiles.Count >= 512 ? null : Profiles[key] = new Profile(key);
    }

    internal static void Start(Config config)
    {
        if (!config.AutoOptimization || string.IsNullOrWhiteSpace(config.PerformanceSqlInstance)) return;
        string build = $"{typeof(AdminToys.AdminToyBase).Module.ModuleVersionId:N}:{typeof(PrefabCosts).Module.ModuleVersionId:N}";
        _db = new CostDatabase(config.PerformanceSqlInstance, build);
        _status = "SQL 连接中";
        _loop = Timing.RunCoroutine(Sync(_db));
    }

    private static IEnumerator<float> Sync(CostDatabase db)
    {
        var read = Task.Run(db.Load);
        while (!read.IsCompleted) yield return Timing.WaitForSeconds(.2f);
        if (read.IsFaulted) Offline(read);
        else
        {
            foreach (var item in read.Result)
            {
                if (!Profiles.TryGetValue(item.Name, out var profile))
                {
                    if (Profiles.Count >= 512) break;
                    Profiles.Add(item.Name, profile = new Profile(item.Name));
                }
                if (profile.Count < 2) profile.EstimateUs = Math.Min(item.MeanUs, 50_000);
            }
            _status = $"SQL 已读 {read.Result.Count}";
            var history = Task.Run(db.History);
            while (!history.IsCompleted) yield return Timing.WaitForSeconds(.1f);
            if (history.IsFaulted) Offline(history);
            else foreach (var row in history.Result)
                ModelSchedule.Seed(row.Name, row.Blocks, row.Ms, row.Prior, row.Samples, row.Merged);
            if (ProjectMER.Singleton.Config!.PrewarmFrequentSchematics)
            {
                var folder = ProjectMER.SchematicsDir;
                long epoch = SchematicCache.Epoch;
                _ = Task.Run(() =>
                {
                    try { SchematicCache.Prewarm(folder, db.Frequent(), epoch); }
                    catch (Exception) { /* Prewarming is optional even when the schema is being upgraded. */ }
                });
            }
        }
        while (true)
        {
            yield return Timing.WaitForSeconds(_offline ? 60f : 5f);
            if (!TakeSamples(out var batch, out var models)) continue;
            var write = Task.Run(() => db.Save(batch, models));
            while (!write.IsCompleted) yield return Timing.WaitForSeconds(.2f);
            if (write.IsFaulted)
            {
                Offline(write);
                // Coalesce failures instead of queuing an unbounded list of retries.
                foreach (var item in models) AddModel(item.Key, item.Value);
                foreach (var sample in batch)
                {
                    var p = Profiles[sample.Name];
                    p.Pending += sample.Count;
                    p.SumUs += sample.MeanUs * sample.Count;
                }
            }
            else
            {
                _offline = false;
                _status = "SQL 已写入";
            }
        }
    }

    private static void Offline(Task task)
    {
        var cause = task.Exception!.GetBaseException();
        if (!_offline) Logger.Warn($"[HMER] SQL unavailable, using memory: {cause.Message}");
        _offline = true;
        _status = "内存（SQL 不可用）";
    }

    private static bool TakeSamples(out List<Sample> batch, out Dictionary<string, CostDatabase.Model> models)
    {
        batch = [];
        models = new(Models, StringComparer.Ordinal);
        Models.Clear();
        foreach (var p in Profiles.Values)
        {
            if (p.Pending == 0) continue;
            batch.Add(new Sample(p.Key, p.Pending, p.SumUs / p.Pending));
            p.Pending = 0;
            p.SumUs = 0;
        }
        return batch.Count + models.Count > 0;
    }

    internal static void Stop()
    {
        Timing.KillCoroutines(_loop);
        if (!_offline && _db is { } db && TakeSamples(out var batch, out var models))
            _ = Task.Run(() =>
            {
                try { db.Save(batch, models); }
                catch (Exception ex) { Logger.Warn($"[HMER] Final SQL flush failed: {ex.Message}"); }
            });
        _db = null;
        _offline = false;
        Models.Clear();
        ModelSchedule.Clear();
        Profiles.Clear();
        ResetStructures();
        _status = "内存";
    }
}
