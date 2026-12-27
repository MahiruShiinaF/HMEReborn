using System.Security.Cryptography;
using ProjectMER.Configs;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;
using Utf8Json;

namespace ProjectMER.Performance;

// Cache immutable bytes only. Every spawn gets its own DTOs before plugin events run.
internal static class SchematicCache
{
    private const int Limit = 32 * 1024 * 1024;
    private static readonly Dictionary<string, byte[]> Memory = new();
    private static readonly Dictionary<string, long> LastUse = new();
    private static long _epoch;
    private static long Now => DateTime.UtcNow.Ticks;
    internal static int Resident { get { lock (Memory) return Memory.Count; } }

    internal static void Trim(long now)
    {
        lock (Memory)
        {
            foreach (var key in LastUse.Where(x => now - x.Value > TimeSpan.TicksPerMinute * 10)
                         .Select(x => x.Key).ToArray())
            {
                if (Memory.Remove(key, out var bytes)) _bytes -= bytes.Length;
                LastUse.Remove(key);
            }
        }
    }

    internal static int Prewarm(string folder, IEnumerable<string> names, long epoch)
    {
        int loaded = 0;
        long budget = 12 * 1024 * 1024;
        foreach (string name in names)
        {
            if (epoch != Epoch || !_enabled || loaded >= 8) break;
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            try
            {
                var file = new FileInfo(Path.Combine(folder, name, name + ".json"));
                if (!file.Exists) file = new FileInfo(Path.Combine(folder, name + ".json"));
                if (!file.Exists || file.Length < 512 || file.Length > budget) continue;
                budget -= file.Length;
                DecodeCore(file, true);
                loaded++;
            }
            catch (Exception) { /* Missing or invalid candidates are handled by normal map loading. */ }
        }
        return loaded;
    }

    internal static long Epoch => System.Threading.Interlocked.Read(ref _epoch);
    private static int _bytes;
    private static string? _directory;
    private static bool _enabled;
    private static int _hits, _misses;
    internal static string Report => $"预编译命中 {_hits} / {_hits + _misses}";

    internal static void Configure(Config config)
    {
        _enabled = config.AutoOptimization;
        _directory = config.SchematicCacheDirectory;
    }

    internal static void Clear()
    {
        lock (Memory)
        {
            _enabled = false;
            _directory = null;
            Memory.Clear();
            LastUse.Clear();
            System.Threading.Interlocked.Increment(ref _epoch);
            _bytes = _hits = _misses = 0;
        }
        VisualPlan.Clear();
    }

    private static byte[] Digest(byte[] bytes)
    {
        using var hash = SHA256.Create();
        return hash.ComputeHash(bytes);
    }

    internal static SchematicObjectDataList Decode(FileInfo file) => DecodeCore(file, false);

    private static SchematicObjectDataList DecodeCore(FileInfo file, bool warming)
    {
        long epoch = Epoch;
        string json = File.ReadAllText(file.FullName);
        SchematicObjectDataList Parse() => JsonSerializer.Deserialize<SchematicObjectDataList>(json)
            is { Blocks: not null } data ? data : throw new InvalidDataException("Missing Blocks in " + file.Name);
        if (!_enabled || json.Length < 512 || json.Length > Limit) return Parse();

        byte[] source = System.Text.Encoding.UTF8.GetBytes(json);
        string key = BitConverter.ToString(Digest(source)).Replace("-", "");
        // Small files can be read on Unity's main thread: disk cache I/O is worker-only.
        string? path = null;
        byte[]? plan;
        lock (Memory) Memory.TryGetValue(key, out plan);
        try
        {
            var directory = _directory;
            if (plan == null && System.Threading.Thread.CurrentThread.IsThreadPoolThread &&
                !string.IsNullOrWhiteSpace(directory) && Path.IsPathRooted(directory))
                path = Path.Combine(directory, key + ".v1.hmercache");
            if (path != null && File.Exists(path) && new FileInfo(path).Length <= Limit)
                plan = File.ReadAllBytes(path);
            if (plan != null)
            {
                var copy = Read(plan, key);
                Remember(key, plan, epoch);
                if (!warming) System.Threading.Interlocked.Increment(ref _hits);
                return copy;
            }
        }
        catch (Exception) { /* An obsolete or truncated plan is disposable. */ }

        if (!warming) System.Threading.Interlocked.Increment(ref _misses);
        var original = Parse();
        try
        {
            var bytes = Compile(original, key);
            if (bytes.Length <= Limit)
            {
                Remember(key, bytes, epoch);
                if (path != null) Save(path, bytes);
            }
        }
        catch (Exception) { /* Unsupported property type or unavailable cache drive: use JSON. */ }
        return original;
    }

    private static void Remember(string key, byte[] bytes, long epoch)
    {
        lock (Memory)
        {
            if (!_enabled || epoch != Epoch) return;
            if (Memory.ContainsKey(key)) { LastUse[key] = Now; return; }
            while (_bytes + bytes.Length > Limit && LastUse.Count > 0)
            {
                string oldest = LastUse.Aggregate((a,b) => a.Value <= b.Value ? a : b).Key;
                LastUse.Remove(oldest);
                if (Memory.Remove(oldest, out var old)) _bytes -= old.Length;
            }
            Memory.Add(key, bytes);
            LastUse[key] = Now;
            _bytes += bytes.Length;
        }
    }

    private static void Save(string path, byte[] bytes)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        long size = 0;
        foreach (var file in dir.EnumerateFiles("*.v1.hmercache").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (file.Name.Length != 77 || !file.Name.Take(64).All(Uri.IsHexDigit)) continue;
            if ((size += file.Length) > 512L * 1024 * 1024) file.Delete();
        }
    }

    private static byte[] Compile(SchematicObjectDataList data, string key)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Vec(Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        void Value(object? value)
        {
            switch (value)
            {
                case null: w.Write((byte)0); break;
                case bool flag: w.Write((byte)1); w.Write(flag); break;
                case string text: w.Write((byte)2); w.Write(text); break;
                case double n: w.Write((byte)3); w.Write(n); break;
                case Dictionary<string, object> map:
                    w.Write((byte)4); w.Write(map.Count);
                    foreach (var pair in map) { w.Write(pair.Key); Value(pair.Value); }
                    break;
                case List<object> list:
                    w.Write((byte)5); w.Write(list.Count);
                    foreach (var child in list) Value(child);
                    break;
                case int integer: w.Write((byte)6); w.Write(integer); break;
                case long number: w.Write((byte)7); w.Write(number); break;
                case float scalar: w.Write((byte)8); w.Write(scalar); break;
                default: throw new InvalidDataException();
            }
        }
        w.Write(key);
        w.Write(data.RootObjectId);
        w.Write(data.Blocks.Count);
        foreach (var b in data.Blocks)
        {
            w.Write(b.ObjectId); w.Write(b.ParentId); w.Write((int)b.BlockType);
            Vec(b.Position); Vec(b.Rotation); Vec(b.Scale);
            Value(b.Name); Value(b.AnimatorName); Value(b.Properties);
        }
        using var hash = SHA256.Create();
        w.Write(hash.ComputeHash(stream.GetBuffer(), 0, (int)stream.Length));
        return stream.ToArray();
    }

    private static SchematicObjectDataList Read(byte[] plan, string key)
    {
        using var hash = SHA256.Create();
        if (plan.Length < 105) throw new InvalidDataException();
        var digest = hash.ComputeHash(plan, 0, plan.Length - 32);
        for (int i = 0; i < digest.Length; i++)
            if (digest[i] != plan[plan.Length - digest.Length + i]) throw new InvalidDataException();
        using var stream = new MemoryStream(plan, 0, plan.Length - 32);
        using var r = new BinaryReader(stream);
        Vector3 Vec() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        object Value(int depth = 0)
        {
            if (depth > 64) throw new InvalidDataException();
            switch (r.ReadByte())
            {
                case 0: return null!;
                case 1: return r.ReadBoolean();
                case 2: return r.ReadString();
                case 3: return r.ReadDouble();
                case 4:
                    var map = new Dictionary<string, object>();
                    for (int n = r.ReadInt32(); n > 0; n--) map.Add(r.ReadString(), Value(depth + 1));
                    return map;
                case 5:
                    var list = new List<object>();
                    for (int n = r.ReadInt32(); n > 0; n--) list.Add(Value(depth + 1));
                    return list;
                case 6: return r.ReadInt32();
                case 7: return r.ReadInt64();
                case 8: return r.ReadSingle();
                default: throw new InvalidDataException();
            }
        }
        if (r.ReadString() != key) throw new InvalidDataException();
        var data = new SchematicObjectDataList { RootObjectId = r.ReadInt32(), CacheHit = true };
        int count = r.ReadInt32();
        if (count < 0 || count > plan.Length / 51) throw new InvalidDataException();
        data.Blocks.Capacity = count;
        for (int i = 0; i < count; i++)
            data.Blocks.Add(new SchematicBlockData
            {
                ObjectId = r.ReadInt32(), ParentId = r.ReadInt32(), BlockType = (BlockType)r.ReadInt32(),
                Position = Vec(), Rotation = Vec(), Scale = Vec(),
                Name = (string)Value(), AnimatorName = (string)Value(), Properties = (Dictionary<string, object>)Value()
            });
        if (stream.Position != stream.Length) throw new InvalidDataException();
        return data;
    }
}
