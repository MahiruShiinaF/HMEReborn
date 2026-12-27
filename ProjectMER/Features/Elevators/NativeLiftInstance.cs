using System.Globalization;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

// One schematic block owns the separately networked, native objects.
internal sealed class NativeLiftInstance : MonoBehaviour
{
    private static readonly HashSet<NativeLiftInstance> Active = new();
    private NativeLiftRuntime? _runtime;
    internal NativeLiftRuntime? Runtime => _runtime;
    internal static bool HasLifts => Active.Count != 0;
    internal static IEnumerable<NativeLiftRuntime> Runtimes
    {
        get { foreach (var lift in Active) if (lift && lift._runtime != null) yield return lift._runtime; }
    }
    internal (int Models, int Panels, int Bound) Inventory => _runtime?.Inventory() ?? default;
    // Existing lift7779.test installations remain enabled without enabling the demo.
    private static readonly string? Port = Environment.GetCommandLineArgs()
        .FirstOrDefault(arg => arg.StartsWith("-port", StringComparison.Ordinal) &&
            ushort.TryParse(arg.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port != 0)
        ?.Substring(5);
    private static bool Marker(string extension) => Port != null &&
        File.Exists(Path.Combine(ProjectMER.PluginDir, $"lift{Port}.{extension}"));
    internal static bool LiveTest => Marker("test");
    internal static bool IsTestEnvironment => LiveTest || Environment.GetEnvironmentVariable("PMER_NATIVE_LIFT_QA") == "1";

    private static bool _started;
    internal static void StartLiveTest()
    {
        if (_started || !IsTestEnvironment || !Marker("demo")) return;
        _started = true;
        try
        {
            var root = ObjectSpawner.SpawnSchematic(new SerializableSchematic {
                // Keep the QA lift away from the map's native Gate A cabin.
                SchematicName="test1-native", Position=new Vector3(73,165,113), Scale=Vector3.one });
            Logger.Info($"[Lift7779] test1-native objects={root.ObjectFromId.Count} at {root.transform.position:F2}");
        }
        catch (Exception ex) { _started = false; Logger.Warn($"[NativeLift] {ex}"); }
    }

    internal static Transform Spawn(SchematicBlockData block, Transform parent)
    {
        var settings = new LiftOptions(block.Properties);
        if (settings.Mode=="Independent" && !IsTestEnvironment)
            throw new InvalidOperationException("原版客户端还不能同步独立层门组和行程，已暂停生成整梯，避免影响地图电梯。");
        var p = block.Properties;
        string Read(string key) => p.TryGetValue(key, out var value) ?
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
        float Number(string key)
        {
            if (!float.TryParse(Read(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
                float.IsNaN(v) || float.IsInfinity(v))
                throw new InvalidDataException("Invalid NativeLift " + key);
            return v;
        }
        string cabin = Read("CabinPrefab"), door = Read("DoorPrefab");
        if (Read("PanelMode") != "Original" || p.ContainsKey("LowerDoorPrefab") && Read("LowerDoorPrefab") != door)
            throw new InvalidDataException("此型号没有可独立生成的原生双层按钮和层门。");
        var height = Number("Height");
        var expectedRun = cabin == "DiagonalCargoElevator_GateB" ? height * 1.76271087f : 0f;
        var run = p.ContainsKey("RunZ") ? Number("RunZ") : expectedRun;
        if (height <= 0 || block.Scale != Vector3.one || parent.lossyScale != Vector3.one ||
            !string.IsNullOrEmpty(block.AnimatorName) || !Mathf.Approximately(run, expectedRun))
            throw new InvalidDataException("整梯需要正高差、原尺寸、固定根和正确的轨道。");
        var root = new GameObject(block.Name);
        root.transform.SetParent(parent, false);
        root.transform.SetLocalPositionAndRotation(block.Position, Quaternion.Euler(block.Rotation));
        var lift = root.AddComponent<NativeLiftInstance>();
        try
        {
            if (Vector3.Dot(root.transform.up,Vector3.up) < .99999f)
                throw new InvalidDataException("整梯只允许绕 Y 轴旋转。");
            byte smoothing = p.ContainsKey("MovementSmoothing")
                ? byte.Parse(Read("MovementSmoothing"), CultureInfo.InvariantCulture) : byte.MaxValue;
            // Old exports may omit the flag or store false. All supported passenger kits use the ride frame.
            if (p.ContainsKey("StableCabinView")) _ = bool.Parse(Read("StableCabinView"));
            const bool stable = true;
            float sway = stable && p.ContainsKey("CabinSwayMm") ? Number("CabinSwayMm") :
                cabin == "DiagonalCargoElevator_GateB" ? 0f : 12f;
            if (sway < 0 || sway > 20) throw new InvalidDataException("CabinSwayMm 范围为 0 至 20 毫米。");
            float ReadStop(string key, float fallback = 0f) => p.ContainsKey(key) ? Number(key) : fallback;
            var lower = new Vector3(ReadStop("LowerX"), 0f, ReadStop("LowerZ"));
            var upper = new Vector3(ReadStop("UpperX"), height, ReadStop("UpperZ", run));
            Quaternion lowerFacing = root.transform.rotation * Quaternion.Euler(0, ReadStop("LowerYaw") % 360f, 0);
            Quaternion upperFacing = root.transform.rotation * Quaternion.Euler(0, ReadStop("UpperYaw") % 360f, 0);
            bool exposedVertical = cabin is "ElevatorChamberNuke" or "ElevatorChamberCargo";
            if (exposedVertical)
            {
                upper.x = lower.x;
                upper.z = lower.z;
                upperFacing = lowerFacing;
            }
            bool manual = !exposedVertical && p.ContainsKey("ManualRoute") && bool.Parse(Read("ManualRoute"));
            float speed = ReadStop("SpeedMultiplier",1f);
            if (speed is < .25f or > 2f) throw new InvalidDataException("电梯速度倍率应为 0.25 到 2。");
            Vector3[] points = Array.Empty<Vector3>();
            if (manual && p.TryGetValue("RoutePoints",out var data))
            {
                if (data is not System.Collections.IEnumerable entries || data is string)
                    throw new InvalidDataException("电梯路径点数组无效。");
                var list = new List<float>();
                foreach (var item in entries)
                {
                    if (list.Count>=96 || !float.TryParse(Convert.ToString(item,CultureInfo.InvariantCulture),
                        NumberStyles.Float,CultureInfo.InvariantCulture,out var value) || !float.IsFinite(value))
                        throw new InvalidDataException("路径坐标无效或超过 32 个点。");
                    list.Add(value);
                }
                if (list.Count%3!=0) throw new InvalidDataException("电梯路径点缺少坐标。");
                points = new Vector3[list.Count/3];
                for(int i=0;i<points.Length;i++) points[i]=root.transform.TransformPoint(
                    new Vector3(list[3*i],list[3*i+1],list[3*i+2]));
            }
            var bend = manual && points.Length==0 ? new Vector3(Number("RouteX"),Number("RouteY"),Number("RouteZ")) : Vector3.zero;
            if (!float.IsFinite(bend.sqrMagnitude) || (manual && Mathf.Abs(bend.y) >= height * .5f))
                throw new InvalidDataException("电梯路线中点必须位于两层之间。");
            string inner = Read("CabinDoorPrefab");
            bool supports914Door = cabin is not ("Scp914ElevatorChamber" or "MiniwaveElevator-chamber") &&
                door is "Elevator Door" or "Elevator Door Gate A" or "Diagonal Cargo Elevator Door" or
                    "Cargo Elevator Door" or "Nuke Elevator Door";
            if (inner != "" && (inner != "914 Door" || !supports914Door))
                throw new InvalidDataException("914 内门仅支持普通电梯；SCP-914 电梯不支持此选项。");
            lift._runtime = NativeLiftRuntime.Create(cabin, door,
                root.transform.TransformPoint(lower), exposedVertical ? root.transform.TransformPoint(lower) + Vector3.up * height : root.transform.TransformPoint(upper),
                lowerFacing, upperFacing, smoothing, stable, exposedVertical ? 0f : sway, root.transform.TransformVector(bend),points,speed, inner != "",manual,settings);
            Active.Add(lift);
            if (lift.isActiveAndEnabled) lift._runtime.Resume();
            var stats = lift.Inventory;
            Logger.Info($"[NativeLift] {block.Name} 服务端注册 {stats.Models} 个模型、{stats.Panels} 个原生面板，高差 {height} 米。未验证客户端可见性。");
            return root.transform;
        }
        catch
        {
            lift.Release();
            Destroy(root);
            throw;
        }
    }

    private void OnEnable() => _runtime?.Resume();
    private void OnDisable() => _runtime?.Pause();
    private void OnDestroy() => Release();
    private void Release()
    {
        Active.Remove(this);
        var previous = _runtime;
        _runtime = null;
        previous?.Dispose();
    }
    internal static void Clear()
    {
        NativeLiftMetrics.Stop();
        _started = false;
        foreach (var lift in Active.ToArray())
        {
            try { lift.Release(); }
            catch (Exception ex) { Logger.Warn($"[NativeLift] 清理失败 {ex}"); }
        }
    }
}
