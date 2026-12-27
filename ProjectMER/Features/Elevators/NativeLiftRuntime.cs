using System.Reflection;
using Watch = System.Diagnostics.Stopwatch;
using AdminToys;
using Interactables.Interobjects;
using Mirror;
using Interactables.Interobjects.DoorUtils;
using PlayerRoles.FirstPersonControl;
using RelativePositioning;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Object = UnityEngine.Object;
using ProjectMER.Performance;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime : IDisposable
{
    private static readonly HashSet<ElevatorGroup> Reserved = new();
    private static readonly Dictionary<uint, NetworkIdentity> Assets = new();
    internal static void IndexModels()
    {
        Assets.Clear();
        foreach (var prefab in FastResources.NetworkedFastResourceDatabase.GetAll())
            if (prefab && (prefab.assetId == 820519043u || prefab.TryGetComponent<ElevatorChamber>(out _) || prefab.TryGetComponent<ElevatorDoor>(out _)))
                Assets[prefab.assetId] = prefab;
    }

    private static NetworkIdentity Model(uint id, string name)
    {
        if (!Assets.TryGetValue(id, out var prefab) || !prefab)
        {
            IndexModels();
            if (!Assets.TryGetValue(id, out prefab) || !prefab)
                throw new InvalidDataException("服务器未注册电梯资源 " + name);
        }
        if (prefab.name != name) throw new InvalidDataException("电梯资源 ID 与型号不符 " + name);
        return prefab;
    }
    private readonly ElevatorGroup _group;
    private readonly LiftObserverSchedule _schedule;
    private readonly ElevatorDoor[] _doors = new ElevatorDoor[2];
    private ElevatorChamber? _cabin;
    private int _innerSampleFrame = -1;
    private float _innerFraction;
    private float InnerFraction
    {
        get
        {
            int frame = Time.frameCount;
            if (_innerSampleFrame != frame)
            {
                _innerFraction = _inner!.GetExactState();
                _innerSampleFrame = frame;
            }
            return _innerFraction;
        }
    }
    private bool _alwaysOpenCabinDoor;
    internal bool HasOpenNativeCabin => _alwaysOpenCabinDoor;
    private ElevatorGroup _clientDoorGroup;
    internal bool InnerDoorClosed => _alwaysOpenCabinDoor ||
        (!_use914 || (_inner && !_inner!.TargetState && InnerFraction <= .001f));
    private bool _disposed;
    internal long HudTicks { get; private set; }
    internal string HudState => _cabin ? $"{_cabin!.CurSequence}  ·  {(Sleeping ? "休眠" : "活动")}" : "已释放";
    internal string HudRoute => $"站点 {_route?.Length ?? 2}  ·  乘客 {_routeRiderOffsets.Count}  ·  观察 {(_cabin ? _cabin!.netIdentity.observers.Count : 0)}";
    internal string PerformanceKey => _cabin && ElevatorPerformanceOptimization.FromAsset(_cabin!.netIdentity.assetId) is { } key
        ? key : "EPO:NativeLift";
    internal string Describe() => $"group={(int)_group} net={(_cabin ? _cabin!.netId : 0)} mode={(_stable ? "stable" : "dynamic")} sequence={(_cabin ? _cabin!.CurSequence.ToString() : "released")} riders={_routeRiderOffsets.Count} sleeping={Sleeping} observers={(_cabin ? _cabin!.netIdentity.observers.Count : 0)} route={_route?.Length ?? 2}";
    internal IEnumerable<uint> NetworkIds()
    {
        if (_cabin) yield return _cabin!.netId;
        if (_inner) yield return _inner!.netId;
        if (_rideFrame) yield return _rideFrame!.netId;
        foreach (var door in _doors) if (door) yield return door.netId;
    }

    private readonly bool _stable;
    private WaypointToy? _rideFrame;
    private Vector3 _frameCenter;
    private byte _frameId;
    private byte RiderWaypoint(ElevatorChamber cab) => _rideFrame ? _frameId : cab.Network_waypointId;

    // The custom door group cannot drive UpdateSequence on stock clients.
    // An independent, moving SL waypoint applies each delta to registered FPCs
    // in LateUpdate, including the local mouse look. It must not jump ahead of
    // the passenger during the client's UpdateRelativePosition.
    private void SpawnRideFrame(ElevatorChamber cab)
    {
        var bounds = cab.WorldspaceBounds;
        _frameCenter = cab.transform.InverseTransformPoint(bounds.Origin);
        var toy = _rideFrame = Object.Instantiate(PrefabManager.Waypoint, bounds.Origin, cab.transform.rotation);
        toy.NetworkIsStatic = false;
        toy.NetworkVisualizeBounds = false;
        toy.NetworkMovementSmoothing = _rideSmoothing;
        toy.NetworkBoundsSize = 2f * bounds.Extents;
        // Inside the cabin this distance score must beat ElevatorWaypoint's -1.
        toy.NetworkPriority = bounds.Extents.magnitude + 1f;
        toy.syncInterval = 0f;
        toy.NetworkPosition = toy.transform.position;
        toy.NetworkRotation = toy.transform.rotation;
        NetworkServer.Spawn(toy.gameObject);
        var frame = toy.GetComponent<AdminToyWaypoint>();
        frame.Priority = toy.NetworkPriority;
        _frameId = new RelativePosition(bounds.Origin).WaypointId;
        if (toy.netId == 0 || !WaypointBase.TryGetWaypoint<AdminToyWaypoint>(_frameId, out var selected) || selected != frame)
            throw new InvalidOperationException("电梯乘客参考系注册失败。");
        // Only the server drives this instance explicitly. Client prefabs retain
        // their stock LateUpdate. Prime the previous transform before boarding.
        toy.enabled = false;
        toy.UpdateWaypointChildren();
    }

    private void MoveRideFrame(Vector3 position, Quaternion rotation)
    {
        if (!_rideFrame) return;
        var toy = _rideFrame!;
        var center = position + rotation * _frameCenter;
        toy.transform.SetPositionAndRotation(center, rotation);
        toy.NetworkPosition = center;
        toy.NetworkRotation = rotation;
        toy.UpdateWaypointChildren();
    }
    private DoorVariant? _inner;
    private Vector3 _innerOffset;
    private bool _use914, _manual;
    private readonly Vector3 _bend;
    private static readonly FieldInfo? TravelTime=typeof(ElevatorChamber).GetField("_travelTime",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static readonly Dictionary<ElevatorChamber,NativeLiftRuntime> Routed=new();
    private static readonly Dictionary<ElevatorChamber,NativeLiftRuntime> AlwaysOpenNative=new();

    [HarmonyLib.HarmonyPatch(typeof(StandardElevatorChamber), "SetInnerDoor")]
    private static class KeepExposedCabinDoorsOpen
    {
        private static void Prefix(StandardElevatorChamber __instance, ref bool __0)
        {
            if (!__0 && AlwaysOpenNative.ContainsKey(__instance)) __0 = true;
        }
    }

    // Last valid FPC sample, used only for bounded escape recovery.
    private readonly record struct RiderState(IFpcRole Role, Vector3 Offset);
    private readonly Dictionary<Player,RiderState> _routeRiderOffsets = new();
    private readonly List<(Player Rider, RiderState State)> _riders = new();
    // All native UpdateMovement calls run on Unity's main thread. The sample
    // is only a broad phase; test nearby players against the live rotated box.
    private static readonly List<Player> Players = new();
    private static readonly List<(Player Player, Vector3 Position)> Candidates = new();
    private static int _candidateFrame = -1;
    private static readonly LiftSpatialIndex CandidateGrid = new();
    private static bool _useGrid;
    private readonly List<int> _nearby = new();

    private readonly Dictionary<Collider,bool> _innerDoorColliders = new();
    private Vector3[]? _route;
    private float[]? _length;
    private Quaternion _fromRotation, _toRotation;
    private float _straightMeters;
    private int _segment = 1;
    private bool _turns, _inTransit;
    private float _checkColliders;
    private int _lastSearch = -1;
    private float _boardingUntil;

    private void Plan(Vector3[] route, Quaternion a, Quaternion b, float lead)
    {
        _route = route;
        _length = new float[route.Length];
        for (int i = 1; i < route.Length; i++)
        {
            float d = Vector3.Distance(route[i-1],route[i]);
            if (!float.IsFinite(d) || d < .001f)
                throw new InvalidDataException("电梯路径点重复或数值无效。");
            _length[i] = _length[i-1]+d;
        }
        _turns = !a.Equals(b);
        _fromRotation = a;
        _toRotation = b;
        _straightMeters = lead;
    }

    private void Follow(ElevatorChamber cab, out Vector3 position, out Quaternion rotation)
    {
        // Match the native arrival clock, which subtracts server lag before opening.
        float t = Mathf.Clamp01(cab.SequenceElapsed / Mathf.Max(.01f, _duration / _speed - _serverLag));
        float p=t<=.5f?OutsideCurve.Evaluate(t):1f-OutsideCurve.Evaluate(1f-t);
        if(cab.DestinationDoor==_doors[0]) p=1f-p;
        var lengths=_length!;
        float d=p*lengths[lengths.Length-1];
        int i=_segment;
        while(i<lengths.Length-1 && lengths[i]<d) i++;
        while(i>1 && lengths[i-1]>d) i--;
        _segment=i;
        position=Vector3.Lerp(_route![i-1],_route[i],Mathf.InverseLerp(lengths[i-1],lengths[i],d));
        // Distance along the path, including manual bends. Reserve room for a
        // continuous turn on short trips rather than snapping at the midpoint.
        float total = lengths[lengths.Length-1];
        rotation = _turns ? Quaternion.Slerp(_fromRotation, _toRotation,
            PMER.Lifts.LiftRouteGeometry.Turn(p,total,_straightMeters)) : _fromRotation;
        if (_swayMeters > 0f && t > 0f && t < 1f)
        {
            float envelope = Mathf.SmoothStep(0f, 1f, Mathf.Min(t, 1f - t) * 6f);
            float angle = 2f * Mathf.PI * t;
            float offset = _swayMeters * envelope * (.8f * Mathf.Sin(3f * angle) + .2f * Mathf.Sin(7f * angle));
            position += rotation * Vector3.right * offset;
        }
    }

    private static void SampleCandidates()
    {
        int frame = Time.frameCount;
        if (_candidateFrame == frame) return;
        Candidates.Clear();
        Players.Clear();
        // LabAPI 2.0 ReadyList wraps List in Where. Copy the backing values
        // into reusable storage and apply the same readiness filter here.
        Players.AddRange(Player.List);
        foreach (var player in Players)
        {
            if (player == null || player.IsDestroyed || !(player.IsDummy || player.IsPlayer && player.IsReady) ||
                !player.IsAlive || player.RoleBase is not IFpcRole role) continue;
            Candidates.Add((player, role.FpcModule.Position));
        }
        Players.Clear();
        // For small-to-medium populations, a direct scan is cheaper than
        // traversing the 3D cells. Keep the index for genuinely large servers.
        _useGrid = Candidates.Count >= 128 && Routed.Count >= 8;
        CandidateGrid.Clear();
        if (_useGrid)
            for (int i=0;i<Candidates.Count;i++)
            {
                var point = Candidates[i].Position;
                CandidateGrid.Add(i,point.x,point.y,point.z);
            }
        _candidateFrame = frame;
    }

    internal static void ReleaseCandidates()
    {
        if (_candidateFrame == -1) return;
        Candidates.Clear();
        CandidateGrid.Clear();
        _candidateFrame = -1;
    }

    private void CaptureRouteRiders(ElevatorChamber cab)
    {
        long measurement = NativeLiftMetrics.BeginCapture();
        _routeTicks = 0;
        long start = measurement != 0 || ((_sample+1) & 7) == 0 ? Watch.GetTimestamp() : 0;
        var bounds = cab.WorldspaceBounds;
        var origin = bounds.Origin;
        // Allow for movement between different cabins' Update calls.
        float radius = bounds.Extents.magnitude + 1f;
        float radiusSq = radius * radius;
        _riders.Clear();
        // Tracked riders must survive the broad phase even after a collision.
        // For everyone else, reject distant samples before a dictionary lookup.
        foreach (var entry in _routeRiderOffsets)
            CaptureCandidate(cab,bounds,entry.Key,entry.Value);
        // Boarding and tracked riders stay frame-accurate. After the cabin is
        // sealed, share a 10 Hz search for newcomers across moving lifts.
        float now = Time.unscaledTime;
        int rate = _routeRiderOffsets.Count == 0 ? (LiftScheduler.Pressure > 0 ? 3 : 5) : 10;
        int window = Mathf.FloorToInt(now * rate + ((int)_group & 3) * .25f);
        if (_lastSearch < 0) _boardingUntil = now + .35f;
        bool search = now < _boardingUntil || window != _lastSearch || _riders.Count != _routeRiderOffsets.Count;
        if (search)
        {
            _lastSearch = window;
            SampleCandidates();
        }
        int checks;
        if (!search) checks = _routeRiderOffsets.Count;
        else if (_useGrid && radius < 64f)
        {
            CandidateGrid.Collect(origin.x,origin.y,origin.z,radius,_nearby);
            foreach (int i in _nearby)
            {
                var sample = Candidates[i];
                if ((sample.Position-origin).sqrMagnitude <= radiusSq && !_routeRiderOffsets.ContainsKey(sample.Player))
                    CaptureCandidate(cab,bounds,sample.Player,default);
            }
            checks = _nearby.Count+_routeRiderOffsets.Count;
        }
        else
        {
            foreach (var sample in Candidates)
                if ((sample.Position-origin).sqrMagnitude <= radiusSq && !_routeRiderOffsets.ContainsKey(sample.Player))
                    CaptureCandidate(cab,bounds,sample.Player,default);
            checks = Candidates.Count+_routeRiderOffsets.Count;
        }
        _routeRiderOffsets.Clear();
        foreach (var (player, state) in _riders)
            _routeRiderOffsets.Add(player, state);
        if (start != 0) _routeTicks = Watch.GetTimestamp() - start;
        if (Profile != null) { Profile.Ticks += _routeTicks; Profile.Checks += checks; }
        NativeLiftMetrics.EndCapture(measurement,checks);
    }

    private void CaptureCandidate(ElevatorChamber cab, Utils.RelativeBounds bounds, Player player, RiderState previous)
    {
        if (player.IsDestroyed ||
            !player.IsAlive || !(player.IsDummy || player.IsPlayer && player.IsReady) ||
            player.RoleBase is not IFpcRole role || role.FpcModule.Noclip.RecentlyActive) return;
        // FPC owns registration via RelativePosition. Never Add the module again:
        // ElevatorWaypoint dispatches once per list entry, including duplicates.
        var module = role.FpcModule;
        Vector3 feet = module.Position;
        if (bounds.Contains(feet))
        {
            if (module.RelativePosition.WaypointId != RiderWaypoint(cab)) return;
            _riders.Add((player, new RiderState(role, cab.transform.InverseTransformPoint(feet))));
            return;
        }

        // Retain the last valid point for a bounded escape between physics ticks.
        if (ReferenceEquals(previous.Role, role) &&
            SameRide(module, cab) &&
            (feet - cab.transform.TransformPoint(previous.Offset)).sqrMagnitude <= 4f * bounds.Extents.sqrMagnitude)
            _riders.Add((player, previous));
    }

    // During a physics slip the received position can still reference the
    // previous frame. Only recover an already tracked player on this waypoint.
    private bool SameRide(FirstPersonMovementModule module, ElevatorChamber cab)
    {
        byte waypoint = RiderWaypoint(cab);
        return module.Motor.ReceivedPosition.WaypointId == waypoint ||
               module.RelativePosition.WaypointId == waypoint;
    }

    private void ClearRouteRiders()
    {
        _riders.Clear();
        _routeRiderOffsets.Clear();
        _nearby.Clear();
        _lastSearch = -1;
    }

    // Only inspect the final pose after ElevatorWaypoint and the motor have run.
    private void RecoverEscapedRiders(ElevatorChamber cab)
    {
        var bounds = cab.WorldspaceBounds;
        foreach (var (player, state) in _riders)
        {
            if (player.IsDestroyed || !player.IsAlive || player.RoleBase is not IFpcRole role ||
                !ReferenceEquals(role, state.Role)) continue;
            var module = role.FpcModule;
            var current = module.Position;
            if (bounds.Contains(current) || module.Noclip.RecentlyActive ||
                !SameRide(module, cab)) continue;
            var target = cab.transform.TransformPoint(state.Offset);
            if (!bounds.Contains(target) || (current - target).sqrMagnitude > 4f * bounds.Extents.sqrMagnitude) continue;
            NativeLiftMetrics.Carry(true);
            if (Profile != null) Profile.Repairs++;
            player.Position = target;
        }
        _riders.Clear();
    }

    // The final waypoint move is inside UpdateSequence. Drop the recovery
    // snapshot immediately afterwards, before other Update callbacks can run.
    [HarmonyLib.HarmonyPatch(typeof(ElevatorChamber), "UpdateSequence")]
    private static class ReleaseAtArrival
    {
        private static void Postfix(ElevatorChamber __instance)
        {
            if (__instance.CurSequence == ElevatorChamber.ElevatorSequence.DoorOpening &&
                Routed.TryGetValue(__instance, out var lift) && lift._riders.Count != 0)
                lift.ClearRouteRiders();
        }
    }

    [HarmonyLib.HarmonyPatch]
    private static class FollowRoute
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            typeof(ElevatorChamber).Assembly.GetTypes().Where(t=>typeof(ElevatorChamber).IsAssignableFrom(t))
            .Select(t=>HarmonyLib.AccessTools.DeclaredMethod(t,"UpdateMovement",new[]{typeof(float),typeof(bool)}))
            .Where(m=>m!=null && !m.IsAbstract);
        private static void Postfix(ElevatorChamber __instance, float __0, bool __1)
        {
            if(!Routed.TryGetValue(__instance,out var lift) || !lift._running) return;
            if (__instance.CurSequence is not (ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving) ||
                __instance.PreviousLevel==__instance.DestinationLevel)
            {
                lift.ClearRouteRiders();
                return;
            }
            var t = __instance.transform;
            long started = lift._routeTicks != 0 ? Watch.GetTimestamp() : 0;
            var position = t.position;
            var rotation = t.rotation;
            if (lift._route != null)
            {
                lift.Follow(__instance, out position, out rotation);
                t.SetPositionAndRotation(position, rotation);
            }
            else if (lift._smoothVerticalRide && !__1)
            {
                // Departure uses LerpUnclamped. SL15's tangent above 3 makes
                // the car back up slightly before it starts moving forward.
                float origin = lift._doors[__instance.PreviousLevel].TargetPosition.y;
                if (__instance.GoingUp ? position.y < origin : position.y > origin)
                {
                    position.y = origin;
                    t.position = position;
                }
            }
            if (lift._inner)
                lift._inner!.transform.SetPositionAndRotation(t.position + rotation * lift._innerOffset, rotation);
            lift.MoveRideFrame(position, rotation);
            if (started != 0)
            {
                long ticks = Watch.GetTimestamp() - started;
                lift._routeTicks += ticks;
                if (lift.Profile != null) lift.Profile.Ticks += ticks;
            }
        }

        private static void Prefix(ElevatorChamber __instance, ref float __0, ref bool __1)
        {
            if (Routed.TryGetValue(__instance, out var lift) && lift._running &&
                __instance.CurSequence is (ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving) &&
                __instance.PreviousLevel != __instance.DestinationLevel)
            {
                lift.CaptureRouteRiders(__instance);
                // SL changes phase only AFTER sampling the outgoing curve.
                // Pass the overshoot to the native incoming curve on this tick,
                // before SL measures the delta and notifies either waypoint.
                if (lift._smoothVerticalRide && !__1 && __0 > 1f)
                {
                    __0 = Mathf.Clamp01((__0 - 1f) * lift._splitRatio);
                    __1 = true;
                }
            }
        }
    }
    private float _serverLag;
    private readonly float _swayMeters;
    private bool _smoothVerticalRide;
    private float _splitRatio;

    private byte _requestedSmoothing;

    private void ConfigureVerticalRide()
    {
        // SL15 lerps with clamp01(dt * smoothing * .3). At 60 fps 255 snaps
        // to each packet. Cap each render-step correction near one third.
        int rate = Mathf.Clamp(Mathf.CeilToInt(1f / (.3f * .052f)), 48, 255);
        _rideSmoothing = (byte)Math.Min((int)_requestedSmoothing, rate);
        if (_rideFrame) _rideFrame!.NetworkMovementSmoothing = _rideSmoothing;
    }

    private NativeLiftRuntime(bool stable, float swayMm, Vector3 bend, LiftOptions settings)
    {
        _settings=settings;
        _stable = stable;
        if(settings.Mode!="Independent")
        {
            _group=settings.Group;
            _schedule=new LiftObserverSchedule((int)_group, LiftScheduler.AllowRemote);
            if(!Reserved.Add(_group))throw new InvalidOperationException("该原版组已被接管。");
            return;
        }
        _bend = bend;
        _swayMeters = stable ? swayMm * .001f : 0f;
        for (int i = 100; i < byte.MaxValue; i++)
        {
            var candidate = (ElevatorGroup)i;
            if (Enum.IsDefined(typeof(ElevatorGroup), candidate) || Reserved.Contains(candidate) ||
                ElevatorChamber.TryGetChamber(candidate, out _) || ElevatorDoor.GetDoorsForGroup(candidate).Any())
                continue;
            _schedule = new LiftObserverSchedule(i, LiftScheduler.AllowRemote);
            Reserved.Add(candidate);
            _group = candidate;
            return;
        }
        throw new InvalidOperationException("没有空闲独立电梯组。");
    }

    internal static NativeLiftRuntime Create(string cabinPrefab, string doorPrefab,
        Vector3 lower, Vector3 upper, Quaternion rotation, Quaternion upperRotation, byte smoothing, bool stable, float swayMm, Vector3 bend, Vector3[] points, float speed, bool use914, bool manual, LiftOptions settings)
    {
        if (!NetworkServer.active || settings.Mode=="Independent" && !NativeLiftInstance.IsTestEnvironment)
            throw new InvalidOperationException("整梯测试需要独立测试服务器。");
        var (cabinId, expectedDoor, doorId) = cabinPrefab switch
        {
            "Elevator Gate A Chamber" => (2731931609u, "Elevator Door Gate A", 3491221603u),
            "DiagonalCargoElevator_GateB" => (3241267286u, "Diagonal Cargo Elevator Door", 1196041917u),
            "ElevatorChamberCargo" => (1323017091u, "Cargo Elevator Door", 1886941126u),
            "ElevatorChamber953" => (2126168180u, "Cargo Elevator Door", 1886941126u),
            "ElevatorChamberNuke" => (912031041u, "Nuke Elevator Door", 691108850u),
            "ElevatorChamber" => (2588580243u, "Elevator Door", 3404893689u),
            "Scp914ElevatorChamber" => (1939239137u, "Elevator Door", 3404893689u),
            "ElevatorChamber Gates" => (1757973841u, "Elevator Door", 3404893689u),
            _ => throw new InvalidDataException("未知原版轿厢 " + cabinPrefab)
        };
        if (doorPrefab != expectedDoor) throw new InvalidDataException("轿厢和层门型号不匹配。");
        var span = upper - lower;
        if (!float.IsFinite(span.sqrMagnitude) || span.y < 3f || (doorId == 3491221603u && span.y <= 3.25f))
            throw new InvalidDataException("层门间距不足或偏离轨道。Gate A 高差需超过 3.25 米，其余至少 3 米。");

        var door = Model(doorId, doorPrefab);
        var cab = Model(cabinId, cabinPrefab);
        if (use914 && cabinPrefab == "MiniwaveElevator-chamber")
            throw new InvalidDataException("Miniwave 升降台不能应用 914 内门选项。");
        if(settings.Mode=="ReuseFreeGroup" && (door.GetComponent<ElevatorDoor>().Group!=settings.Group ||
            ElevatorChamber.TryGetChamber(settings.Group,out _) || ElevatorDoor.GetDoorsForGroup(settings.Group).Count!=0))
            throw new InvalidOperationException("复用要求门的默认组匹配且原轿厢及层门均已释放。");
        bool exposedNativeCabin = cabinPrefab is "Elevator Gate A Chamber" or "ElevatorChamberNuke" or "ElevatorChamberCargo";
        var lift = new NativeLiftRuntime(stable, swayMm, bend,settings)
            { _use914 = use914 && !exposedNativeCabin && cabinPrefab != "ElevatorChamber953",
              _alwaysOpenCabinDoor = exposedNativeCabin, _manual = manual };
        try
        {
            lift.Spawn(door, cab, lower, upper, rotation, upperRotation, smoothing, points, speed);
            return lift;
        }
        catch
        {
            lift.Dispose();
            throw;
        }
    }

    private void Spawn(NetworkIdentity door, NetworkIdentity cab, Vector3 lower, Vector3 upper,
        Quaternion rotation, Quaternion upperRotation, byte smoothing, Vector3[] points, float speed)
    {
        var field = GroupField;
        if (field?.FieldType != typeof(ElevatorGroup) || field.IsInitOnly)
            throw new MissingFieldException("当前游戏版本的 ElevatorDoor._group 不兼容，停止生成独立电梯。");
        if (Target == null || Top == null || Bottom == null || Top.IsInitOnly || Bottom.IsInitOnly)
            throw new MissingFieldException("当前游戏版本的电梯行程字段不兼容，停止生成独立电梯。");
        // Configure before activation so no copy registers with the original map group.
        var stage = new GameObject("NativeLiftStage");
        stage.SetActive(false);
        try
        {
            var offset = (Vector3)Target.GetValue(door.GetComponent<ElevatorDoor>());
            bool replace=_settings.Mode=="ReplaceNative";
            if(replace) Borrow(cab,door,lower,upper,rotation,upperRotation);
            var travel = (upper + upperRotation * offset) - (lower + rotation * offset);
            if(!replace) for (int i = 0; i < 2; i++)
            {
                var facing = i == 0 ? rotation : upperRotation;
                var obj = Object.Instantiate(door.gameObject, i == 0 ? lower : upper, facing, stage.transform);
                var d = _doors[i] = obj.GetComponent<ElevatorDoor>();
                field.SetValue(d, _group);
                if (d.Group != _group) throw new InvalidOperationException("Door group not set");
                PositionGateBPanel(d,i,d.transform.TransformPoint(offset));
                var leg = travel + (i == 0 ? 2f : -2f) * _bend;
                FitTravel(d, Quaternion.Inverse(facing) * leg);
                if (i == 0 && door.assetId == 3491221603u) FitGateHeadroom(d, upper);
                Activate(d);
                // Map doors ignore state changes for their first 255 frames. A
                // runtime landing may already be open and accept its first call
                // inside that window, leaving the close transition undetected.
                if (_alwaysOpenCabinDoor) LandingWarmup.SetValue(d, (byte)0);
            }
            var chamber = replace ? _cabin!.gameObject : Object.Instantiate(cab.gameObject, _doors[0].TargetPosition, rotation, stage.transform);
            _cabin = chamber.GetComponent<ElevatorChamber>();
            _duration=(float)TravelTime!.GetValue(_cabin);
            _serverLag = (float)ChamberField("_serverLagCompensation").GetValue(_cabin);
            _clock = typeof(ElevatorChamber).GetField("_sequenceStopwatch", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_cabin) as Watch;
            _speed=speed;
            if (speed!=1f)
            {
                if (TravelTime==null || TravelTime.IsInitOnly || TravelTime.GetValue(_cabin) is not float duration || duration<=0)
                    throw new InvalidDataException("当前轿厢不支持调速。");
                TravelTime.SetValue(_cabin,duration/speed);
            }
            var from = _doors[0].TargetPosition;
            var to = _doors[1].TargetPosition;
            bool turns = Quaternion.Angle(rotation, upperRotation) > .01f;
            var path = PMER.Lifts.LiftRouteGeometry.Build(from,to,lower,upper,rotation,upperRotation,
                door.assetId == 1196041917u, door.assetId == 3404893689u, _manual, _bend, points, out float lead,
                door.assetId == 3491221603u);
            _smoothVerticalRide = cab.assetId is 912031041u or 1323017091u;
            // Only the two exposed vertical cabins interpolate the passenger
            // waypoint on clients. Keep the same value on health-check respawn.
            _requestedSmoothing = smoothing;
            if (_smoothVerticalRide)
            {
                float split = (float)ChamberField("_teleportRelativeTime").GetValue(_cabin);
                if (!(split > 0f && split < 1f))
                    throw new InvalidDataException("原版垂直电梯分段时间无效。");
                _splitRatio = split / (1f - split);
                ConfigureVerticalRide();
            }
            if (!_smoothVerticalRide && (replace || _stable || turns || path.Length > 2))
            {
                Plan(path,rotation,upperRotation,lead);
                Routed.Add(_cabin, this);
            }
            else if (_smoothVerticalRide && _stable)
                Routed.Add(_cabin, this);
            _cabin.NetworkAssignedGroup = _group;
            if (_alwaysOpenCabinDoor)
            {
                _clientDoorGroup = replace ? _group : door.GetComponent<ElevatorDoor>().Group;
                AlwaysOpenNative[_cabin] = this;
                _openIdentity = _cabin.netIdentity;
                OpenOnSpawn.Add(_openIdentity, this);
            }
            // Cargo and 914 include a map-specific return to Level 0 after a few seconds.
            if (!NativeGateB && chamber.TryGetComponent<ElevatorAutoReturn>(out var autoReturn))
                autoReturn.enabled = false;
            if (!replace)
            {
                if(_settings.Initial>=0 || _alwaysOpenCabinDoor)
                {
                    ChamberField("_randomInitialDestination").SetValue(_cabin,false);
                    // No previous landing: native StartSequence docks directly instead of running an empty trip.
                    ChamberField("<PreviousLevel>k__BackingField").SetValue(_cabin,-1);
                    _cabin.Network_syncDestinationLevel=(byte)(_settings.Initial >= 0 ? _settings.Initial : UnityEngine.Random.Range(0,2));
                    if (_alwaysOpenCabinDoor)
                    {
                        var stop = _doors[_cabin.Network_syncDestinationLevel];
                        chamber.transform.SetPositionAndRotation(stop.TargetPosition, stop.transform.rotation);
                    }
                }
                Activate(_cabin);
            }
            if (_stable) SpawnRideFrame(_cabin);
            if (_use914)
            {
                _innerOffset = new Vector3(0f, 0f, -.07f) - offset;
                var source = Model(820519043u, "914 Door").GetComponent<DoorVariant>();
                if (!source) throw new InvalidDataException("914 Door 缺少原生门控制器。");
                _inner = Object.Instantiate(source, chamber.transform.TransformPoint(_innerOffset), rotation);
                foreach (var collider in _inner.GetComponentsInChildren<Collider>(true))
                    _innerDoorColliders[collider] = collider.enabled;
                _inner.NetworkTargetState = true;
                NetworkServer.Spawn(_inner.gameObject);
                if (_inner.netId != 0 && NetworkServer.spawned.TryGetValue(_inner.netId, out var net) && net == _inner.netIdentity)
                    Logger.Info($"[NativeLift] group={_group} 914 Door net={_inner.netId}");
                else throw new InvalidOperationException("914 内门未完成网络注册。");
            }
            Control=new API.Elevators.Elevator(this,_cabin,_doors,_settings);
            if (NativeGateB) OpenGateBBridge();
            NativeLiftPanelRouter.Register(_cabin, this);
            // Keep the three native ElevatorPanels unobstructed. Even the demo waits for user input.
            float threshold = .01f * (1f - smoothing / 255f);
            _thresholdSq = threshold * threshold;
            _last = _previous = _cabin.transform.position;
            _previousRotation = _cabin.transform.rotation;
            _ready = _cabin.IsReadyForUserInput;
            _lower = _doors[0].TargetState;
            _upper = _doors[1].TargetState;
        }
        finally { Object.Destroy(stage); }
    }

    private static SpawnMessage Pose(NetworkIdentity id)
    {
        var t = id.transform;
        return new SpawnMessage {
            netId = id.netId, assetId = id.assetId, position = t.position,
            rotation = t.rotation, scale = t.localScale,
            payload = new ArraySegment<byte>(Array.Empty<byte>())
        };
    }

    private bool DockedOpen(Vector3 pos) =>
        (_doors[0].TargetState && (pos - _doors[0].TargetPosition).sqrMagnitude < .0004f) ||
        (_doors[1].TargetState && (pos - _doors[1].TargetPosition).sqrMagnitude < .0004f);

    // Both are independent network roots. Use the SAME observation frame for
    // the door as for its cabin, including rider sway.
    private void SendPose(NetworkConnectionToClient conn, SpawnMessage cabin, NetworkIdentity? inner, SpawnMessage door)
    {
        conn.Send(cabin, Channels.Reliable);
        _packets++;
        if (inner == null || !inner.observers.ContainsKey(conn.connectionId)) return;
        conn.Send(door, Channels.Reliable);
        _packets++;
    }

    // Mirror normally sends a dirty toy to everyone. Serialize it once before
    // the broadcast so that a rider never gets just the floor or just the frame.
    private delegate void WriteDelta(NetworkIdentity id, bool initial, NetworkWriter owner, NetworkWriter observers);
    private static readonly WriteDelta SerializeDelta = (WriteDelta)typeof(NetworkIdentity)
        .GetMethod("SerializeServer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, new[] { typeof(bool), typeof(NetworkWriter), typeof(NetworkWriter) }, null)!
        .CreateDelegate(typeof(WriteDelta));

    private readonly List<(NetworkConnectionToClient Connection, bool Frame)> _receivers = new();

    private void Broadcast(ElevatorChamber cab, Vector3 pos, bool travelling, bool critical, bool refreshOnly)
    {
        var toy = _rideFrame;
        var frame = toy ? toy!.netIdentity : null;
        var id = cab.netIdentity;
        double now = Time.unscaledTimeAsDouble;
        int nearHz = ProjectMER.Singleton.Config?.NativeLiftObserverHz ?? 0;
        int pressure = LiftScheduler.ModelPressure(id.assetId);
        bool needFrame = false;
        try
        {
            foreach (var conn in id.observers.Values)
            {
                if (!conn.isReady || !conn.identity) continue;
                bool hasFrame = frame && frame!.observers.ContainsKey(conn.connectionId);
                bool refresh = _refresh.Count != 0 && _refresh.Remove(conn.connectionId);
                if (refreshOnly && !refresh) continue;
                var eye = LiftScheduler.Observer(conn);
                var player = eye.Player;
                // Routed cabins (including Gate A) hold the rider's local view
                // until docking, independently of the inner door animator.
                // Nuke and ServerRoom have no routed path and stream continuously.
                bool rider = false;
                if (player != null && _routeRiderOffsets.TryGetValue(player, out var state))
                {
                    rider = true;
                    if (_route != null && travelling && hasFrame && ReferenceEquals(player.RoleBase, state.Role) &&
                        player.IsAlive && !state.Role.FpcModule.Noclip.RecentlyActive &&
                        state.Role.FpcModule.RelativePosition.WaypointId == _frameId) continue;
                }
                if (!_schedule.Due(conn.connectionId, eye.Identity, (eye.Position-pos).sqrMagnitude,
                        now, critical || rider || refresh, nearHz, pressure, eye.View)) continue;
                _receivers.Add((conn, hasFrame));
                needFrame |= hasFrame;
            }

            // Suppress Mirror's independent dirty broadcast on skipped ticks;
            // the next scheduled update always writes both position and rotation.
            if (!needFrame && toy) toy!.ClearAllDirtyBits();
            if (_receivers.Count == 0) return;
            var pose = Pose(id);
            var inner = _inner ? _inner!.netIdentity : null;
            var door = inner ? Pose(inner!) : default;
            if (inner)
            {
                door.position = pose.position + pose.rotation * _innerOffset;
                door.rotation = pose.rotation;
            }
            using var observers = needFrame ? NetworkWriterPool.Get() : null;
            EntityStateMessage update = default;
            if (needFrame)
            {
                toy!.SetSyncVarDirtyBit(3UL);
                using var owner = NetworkWriterPool.Get();
                SerializeDelta(frame!, false, owner, observers!);
                update = new EntityStateMessage { netId = frame!.netId, payload = observers!.ToArraySegment() };
                if (update.payload.Count == 0) throw new InvalidOperationException("电梯移动参考系未生成同步数据。");
            }
            int before = _packets, frames = 0;
            foreach (var (conn, hasFrame) in _receivers)
            {
                SendPose(conn, pose, inner, door);
                if (!hasFrame) continue;
                conn.Send(update, Channels.Reliable);
                frames++;
            }
            if (_poseSize == 0) _poseSize = Size(pose);
            if (frames > 0 && _deltaHeader == 0) _deltaHeader = Size(update) - update.payload.Count;
            LiftScheduler.Sent((_packets - before) * _poseSize + frames * (_deltaHeader + update.payload.Count));
            _samples++;
        }
        finally { _receivers.Clear(); }
    }

    private Vector3 _last, _previous;
    private Quaternion _previousRotation;
    private float _thresholdSq;
    private int _packets, _samples;
    private bool _settling, _ready, _lower, _upper;
    private byte _rideSmoothing;
    private bool _running;
    private float _logAfter;
    internal bool Sleeping { get; private set; }

    internal void Wake()
    {
        if (!_running || _disposed || !Sleeping) return;
        OnTimer();
        LiftScheduler.Wake(this);
    }

    internal void Resume()
    {
        if (_running || _disposed) return;
        _running = true;
        NativeLiftMetrics.Attach(this);
        _cabin!.OnSequenceChanged += Wake;
        foreach (var door in _doors)
        {
            door.OnStateChanged += Wake;
            door.OnLockChanged += Wake;
        }
        if (_inner) _inner!.OnStateChanged += Wake;
        OnTimer();
        LiftScheduler.Wake(this);
    }

    internal void Pause()
    {
        if (!_running) return;
        _running = false;
        if (_cabin) _cabin!.OnSequenceChanged -= Wake;
        foreach (var door in _doors)
        {
            if (!door) continue;
            door.OnStateChanged -= Wake;
            door.OnLockChanged -= Wake;
        }
        if (_inner) _inner!.OnStateChanged -= Wake;
        _refresh.Clear();
        Profile?.Awake();
        LiftScheduler.Remove(this);
        ClearRouteRiders();
        _schedule.Reset();
    }

    internal void ReportFailure(Exception error)
    {
        if (Time.unscaledTime < _logAfter) return;
        _logAfter = Time.unscaledTime + 5;
        Logger.Warn($"[NativeLift] {_group}: {error}");
    }

    internal void Forget(Player player)
    {
        if (player.ConnectionToClient is { } conn)
        {
            _schedule.Forget(conn.connectionId);
            _refresh.Remove(conn.connectionId);
            _gateClearance?.Forget(conn.connectionId);
        }
        _routeRiderOffsets.Remove(player);
        for (int i = _riders.Count - 1; i >= 0; --i)
            if (ReferenceEquals(_riders[i].Rider, player)) _riders.RemoveAt(i);
        Control.Forget(player);
    }

    // Normalized heights sampled from a paired native car at eighths of a ride.
    // Mirror the second half so direction changes never alter docking alignment.
    private static readonly AnimationCurve OutsideCurve = new(
        new Keyframe(0f, 0f, .26f, .26f),
        new Keyframe(.125f, .0387f, .39f, .39f),
        new Keyframe(.25f, .1046f, .72f, .72f),
        new Keyframe(.375f, .2439f, 1.69f, 1.69f),
        new Keyframe(.5f, .5f, 2.45f, 2.45f));

    // Sample after native Update. Do not smooth a second time or forward the
    // previous frame's pose while the game is already moving the passengers.
    internal void SyncAfterMovement()
    {
        var cab = _cabin;
        if (_disposed || !cab || !_doors[0] || !_doors[1] || !NetworkServer.active)
        {
            Pause();
            ClearRouteRiders();
            return;
        }
        var id = cab!.netIdentity;
        if (!id || id.netId == 0) return;
        HudTicks++;
        Control.Tick();
        if (_disposed) return;
        Vector3 pos = cab.transform.position;
        var rotation = cab.transform.rotation;
        CheckHealth(cab, pos, rotation);
        _gateClearance?.Update(cab);
        if (_refresh.Count != 0 && Time.unscaledTime > _refreshUntil) _refresh.Clear();
        bool idleOpen = _lower || _upper;
        if (cab.CurSequence == ElevatorChamber.ElevatorSequence.Ready && _ready &&
            _lower == _doors[0].TargetState && _upper == _doors[1].TargetState &&
            !_settling && !_inTransit && !_forcePose && _refresh.Count == 0 &&
            _routeRiderOffsets.Count == 0 && _riders.Count == 0 &&
            pos.Equals(_previous) && rotation.Equals(_previousRotation) &&
            (!_inner || _inner!.TargetState && InnerFraction >= .999f))
        {
            if (Control.CanSleep && Control.WakeAt > Time.time && !Sleeping && _running)
            {
                Sleeping = true;
                Profile?.Sleep();
                LiftScheduler.Sleep(this, Control.WakeAt, (int)_group);
            }
            NativeLiftMetrics.Idle();
            return;
        }
        Wake();
        // Arrival can open the doors before the last waypoint notification.
        // Release first so disembarking cannot trigger recovery.
        bool travelling = cab.CurSequence is ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving;
        if (!travelling) ClearRouteRiders();
        else if (_riders.Count != 0) RecoverEscapedRiders(cab);
        bool turning = !rotation.Equals(_previousRotation);
        _previousRotation = rotation;
        bool moved = turning || !pos.Equals(_previous);
        _previous = pos;
        if (_inner)
        {
            // Animation can overwrite collider state. Check during the transition,
            // then only audit a settled inner door at low frequency.
            if (_inner && (_inTransit != travelling || Time.unscaledTime >= _checkColliders ||
                (!travelling && (_inner!.TargetState ? InnerFraction < .999f : InnerFraction > .001f))))
            {
                _inTransit = travelling;
                _checkColliders = Time.unscaledTime + .25f;
                foreach (var (collider, wasEnabled) in _innerDoorColliders)
                {
                    bool enabled = !travelling && wasEnabled;
                    if (collider && collider.enabled != enabled) collider.enabled = enabled;
                }
            }
            bool innerOpen = _alwaysOpenCabinDoor || DockedOpen(pos);
            if (_inner)
            {
                if (moved && _route == null) _inner!.transform.SetPositionAndRotation(pos + rotation * _innerOffset, rotation);
                if (_inner!.TargetState != innerOpen) _inner.NetworkTargetState = innerOpen;
            }
        }
        bool sendBody = _stable ? moved || _settling :
            turning || (moved ? (pos-_last).sqrMagnitude > _thresholdSq : _settling);
        if (sendBody || _forcePose || _refresh.Count != 0)
        {
            if (id.observers.Count > 0)
                Broadcast(cab, pos, travelling, _forcePose || !moved || !_settling || !travelling, !sendBody && !_forcePose);
            else if (_rideFrame) _rideFrame!.ClearAllDirtyBits();
        }
        _forcePose = false;
        if (!moved && _settling) _schedule.Reset();
        if (sendBody) _last = pos;
        _settling = moved;
        if (_lower != _doors[0].TargetState || _upper != _doors[1].TargetState ||
            _ready != cab.IsReadyForUserInput)
        {
            _lower = _doors[0].TargetState;
            _upper = _doors[1].TargetState;
            _ready = cab.IsReadyForUserInput;
            if (NativeLiftMetrics.Collecting)
                Logger.Info($"[NativeLift] group={_group} level={cab.DestinationLevel} ready={_ready} frames={_samples} poses={_packets}");
            _packets = 0;
            _samples = 0;
        }
    }

    private static void Activate(NetworkBehaviour part)
    {
        if (part.GetComponentsInChildren<ElevatorPanel>(true).Length != 1)
            throw new InvalidOperationException("原版电梯面板数量异常 " + part.name);
        part.transform.SetParent(null, true);
        NetworkServer.Spawn(part.gameObject);
        if (part.netId == 0 || !NetworkServer.spawned.TryGetValue(part.netId, out var net) || net != part.netIdentity)
            throw new InvalidOperationException("原版电梯网络对象未创建 " + part.name);
    }

    private GateClearance? _gateClearance;

    private void FitGateHeadroom(ElevatorDoor lower, Vector3 upper)
    {
        if (lower.gameObject.activeInHierarchy || lower.Group != _group)
            throw new InvalidOperationException("Expected a staged Gate A lower door");

        float rise = upper.y - lower.transform.position.y;
        float top = 0f;
        foreach(var box in lower.GetComponentsInChildren<BoxCollider>(true))
        {
            var t=box.transform;
            if(!t.parent || t.parent.name!="ElevatorDoor_Double" ||
                (t.name!="Invisible Collider" && t.name!="Extra Collider"))continue;
            var size=box.size;
            var center=box.center;
            var up=t.InverseTransformVector(Vector3.up);
            int axis=Mathf.Abs(up.x) > Mathf.Abs(up.y) ? 0 : 1;
            if (Mathf.Abs(up.z) > Mathf.Abs(up[axis])) axis = 2;
            var vertical=Vector3.zero;
            vertical[axis]=1f;
            var world=t.TransformVector(vertical);
            if(Mathf.Abs(world.normalized.y)<.99999f)throw new InvalidOperationException("Non-vertical door");
            float y=t.TransformPoint(center).y-lower.transform.position.y;
            float h=.5f*size[axis]*Mathf.Abs(world.y);
            if(y+h<=rise-.05f)continue;
            top = Mathf.Max(top, y + h);
            float reduction=y+h-(rise-.05f);
            if(reduction>=2*h)throw new InvalidOperationException("Unexpected lintel shape");
            size[axis]-=reduction/Mathf.Abs(world.y);
            center[axis]-=.5f*reduction/world.y;
            box.center=center;
            box.size=size;
        }
        if (top > 0f) _gateClearance = new GateClearance(lower, upper, (rise - .05f) / top);
    }

    // The TargetPosition getter depends on Awake. The serialized docking offset is
    // already available under the inactive stage. Both halves must meet exactly.
    private static FieldInfo? Point(string name)
    {
        var field = typeof(ElevatorDoor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return field?.FieldType == typeof(Vector3) ? field : null;
    }

    private static readonly FieldInfo? GroupField = typeof(ElevatorDoor).GetField("_group", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo LandingWarmup = HarmonyLib.AccessTools.Field(typeof(DoorVariant), "_existenceCooldown");
    private static readonly FieldInfo? Target = Point("_targetPosition");
    private static readonly FieldInfo? Top = Point("_topPosition");
    private static readonly FieldInfo? Bottom = Point("_bottomPosition");

    private void FitTravel(ElevatorDoor door, Vector3 span, bool allowActive = false)
    {
        if ((!allowActive && door.gameObject.activeInHierarchy) || door.Group != _group || door.transform.lossyScale != Vector3.one)
            throw new InvalidOperationException("Unexpected staged landing transform");
        var target = (Vector3)Target!.GetValue(door);
        Top!.SetValue(door, target + span * .5f);
        Bottom!.SetValue(door, target - span * .5f);
    }

    internal (int Models, int Panels, int Bound) Inventory()
    {
        int models = 0, panels = 0, bound = 0;
        void Count(NetworkBehaviour? part)
        {
            if (!part || !NetworkServer.spawned.TryGetValue(part!.netId, out var net) || net != part.netIdentity) return;
            models++;
            foreach (var panel in part.GetComponentsInChildren<ElevatorPanel>(true))
            {
                panels++;
                if (_cabin && panel.AssignedChamber == _cabin) bound++;
            }
        }
        Count(_cabin);
        Count(_inner);
        foreach (var door in _doors) Count(door);
        return (models, panels, bound);
    }

    private static void Remove(NetworkBehaviour? part)
    {
        if (!part) return;
        if (part!.netId != 0 && NetworkServer.spawned.TryGetValue(part.netId, out var net) && net == part.netIdentity)
            NetworkServer.Destroy(part.gameObject);
        else
            Object.Destroy(part.gameObject);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NativeLiftMetrics.Detach(this);
        Control?.Release();
        ClearRouteRiders();
        ReleaseCandidates();
        Pause();
        _gateClearance?.Dispose();
        if (_cabin is not null)
        {
            Routed.Remove(_cabin);
            AlwaysOpenNative.Remove(_cabin);
            if (_openIdentity is not null) OpenOnSpawn.Remove(_openIdentity);
            NativeLiftPanelRouter.Unregister(_cabin);
        }
        if(_settings.Mode=="ReplaceNative")
        {
            if (_bridge) _bridge!.localRotation = _bridgePose;
            try { Remove(_rideFrame); Remove(_inner); }
            finally
            {
                try { _restore?.Invoke(); }
                finally { Reserved.Remove(_group); }
            }
            return;
        }
        try
        {
            try { Remove(_rideFrame); Remove(_inner); }
            finally { Remove(_cabin); }
        }
        finally
        {
            try { Remove(_doors[0]); }
            finally
            {
                try { Remove(_doors[1]); }
                finally { Reserved.Remove(_group); }
            }
        }
    }
}
