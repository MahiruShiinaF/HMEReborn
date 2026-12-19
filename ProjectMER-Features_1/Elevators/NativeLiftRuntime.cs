using System.Reflection;
using AdminToys;
using Interactables.Interobjects;
using Mirror;
using Interactables.Interobjects.DoorUtils;
using PlayerRoles.FirstPersonControl;
using RelativePositioning;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Object = UnityEngine.Object;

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
    private CabinLeaves? _leaves;
    internal bool InnerDoorClosed => (_leaves == null || _leaves.Closed) &&
        (!_use914 || (_inner && !_inner!.TargetState && _inner.GetExactState() <= .001f));
    private bool _disposed;
    internal string Describe() => $"group={(int)_group} net={(_cabin ? _cabin!.netId : 0)} mode={(_stable ? "stable" : "dynamic")} sequence={(_cabin ? _cabin!.CurSequence.ToString() : "released")} riders={_routeRiderOffsets.Count} observers={(_cabin ? _cabin!.netIdentity.observers.Count : 0)} route={_route?.Length ?? 2}";
    internal IEnumerable<uint> NetworkIds()
    {
        if (_cabin) yield return _cabin!.netId;
        if (_inner) yield return _inner!.netId;
        if (_rideFrame) yield return _rideFrame!.netId;
        foreach (var door in _doors) if (door) yield return door.netId;
        if (_leaves != null) foreach (uint id in _leaves.NetworkIds()) yield return id;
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
        toy.NetworkMovementSmoothing = 0;
        toy.NetworkBoundsSize = 2f * bounds.Extents;
        // Inside the cabin this distance score must beat ElevatorWaypoint's -1.
        toy.NetworkPriority = bounds.Extents.magnitude + 1f;
        toy.syncInterval = 0f;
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
        _fromRotation = a;
        _toRotation = b;
        _straightMeters = lead;
    }

    private void Follow(ElevatorChamber cab, out Vector3 position, out Quaternion rotation)
    {
        float t=Mathf.Clamp01(cab.AbsoluteProgress);
        float p=t<=.5f?OutsideCurve.Evaluate(t):1f-OutsideCurve.Evaluate(1f-t);
        if(cab.DestinationDoor==_doors[0]) p=1f-p;
        var lengths=_length!;
        float d=p*lengths[lengths.Length-1];
        int i=1;
        while(i<lengths.Length-1&&lengths[i]<d) i++;
        position=Vector3.Lerp(_route![i-1],_route[i],Mathf.InverseLerp(lengths[i-1],lengths[i],d));
        // Distance along the path, including manual bends. Reserve room for a
        // continuous turn on short trips rather than snapping at the midpoint.
        float total = lengths[lengths.Length-1];
        float turn = PMER.Lifts.LiftRouteGeometry.Turn(p,total,_straightMeters);
        rotation = Quaternion.Slerp(_fromRotation, _toRotation, turn);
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

    private static void ReleaseCandidates()
    {
        if (_candidateFrame == -1) return;
        Candidates.Clear();
        CandidateGrid.Clear();
        _candidateFrame = -1;
    }

    private void CaptureRouteRiders(ElevatorChamber cab)
    {
        long measurement = NativeLiftMetrics.BeginCapture();
        SampleCandidates();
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
        int checks;
        if (_useGrid && radius < 64f)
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
            module.Motor.ReceivedPosition.WaypointId == RiderWaypoint(cab) &&
            (feet - cab.transform.TransformPoint(previous.Offset)).sqrMagnitude <= 4f * bounds.Extents.sqrMagnitude)
            _riders.Add((player, previous));
    }

    private void ClearRouteRiders()
    {
        _riders.Clear();
        _routeRiderOffsets.Clear();
        _nearby.Clear();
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
                module.Motor.ReceivedPosition.WaypointId != RiderWaypoint(cab)) continue;
            var target = cab.transform.TransformPoint(state.Offset);
            if (!bounds.Contains(target) || (current - target).sqrMagnitude > 4f * bounds.Extents.sqrMagnitude) continue;
            NativeLiftMetrics.Carry(true);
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
        private static void Postfix(ElevatorChamber __instance)
        {
            if(!Routed.TryGetValue(__instance,out var lift)) return;
            if (__instance.CurSequence is not (ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving) ||
                __instance.PreviousLevel==__instance.DestinationLevel)
            {
                lift.ClearRouteRiders();
                return;
            }
            var t = __instance.transform;
            lift.Follow(__instance, out var position, out var rotation);
            t.SetPositionAndRotation(position, rotation);
            if (lift._inner)
                lift._inner!.transform.SetPositionAndRotation(t.position + rotation * lift._innerOffset, rotation);
            lift.MoveRideFrame(position, rotation);
        }

        private static void Prefix(ElevatorChamber __instance)
        {
            if (Routed.TryGetValue(__instance, out var lift) &&
                __instance.CurSequence is (ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving) &&
                __instance.PreviousLevel != __instance.DestinationLevel)
                lift.CaptureRouteRiders(__instance);
        }
    }
    private readonly float _swayMeters;


    private NativeLiftRuntime(bool stable, float swayMm, Vector3 bend, LiftOptions settings)
    {
        _settings=settings;
        _stable = stable;
        if(settings.Mode!="Independent")
        {
            _group=settings.Group;
            _schedule=new LiftObserverSchedule((int)_group);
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
            _schedule = new LiftObserverSchedule(i);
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
        if (use914 && (cabinPrefab is "Scp914ElevatorChamber" or "MiniwaveElevator-chamber"))
            throw new InvalidDataException("SCP-914 电梯和 Miniwave 升降台不能应用 914 内门选项。");
        if (stable && doorId != 3404893689u)
            throw new InvalidDataException("StableCabinView 仅支持普通门的直梯。");
        if(settings.Mode=="ReuseFreeGroup" && (door.GetComponent<ElevatorDoor>().Group!=settings.Group ||
            ElevatorChamber.TryGetChamber(settings.Group,out _) || ElevatorDoor.GetDoorsForGroup(settings.Group).Count!=0))
            throw new InvalidOperationException("复用要求门的默认组匹配且原轿厢及层门均已释放。");
        if(settings.Mode!="Independent" && cabinPrefab=="Scp914ElevatorChamber")
            throw new InvalidDataException("不接管 914。");
        var lift = new NativeLiftRuntime(stable, swayMm, bend,settings) { _use914 = use914, _manual = manual };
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
                var leg = travel + (i == 0 ? 2f : -2f) * _bend;
                FitTravel(d, Quaternion.Inverse(facing) * leg);
                if (i == 0 && door.assetId == 3491221603u) FitGateHeadroom(d, upper.y - lower.y);
                Activate(d);
            }
            var chamber = replace ? _cabin!.gameObject : Object.Instantiate(cab.gameObject, _doors[0].TargetPosition, rotation, stage.transform);
            _cabin = chamber.GetComponent<ElevatorChamber>();
            _duration=(float)TravelTime!.GetValue(_cabin);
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
            if (replace || _stable || turns || path.Length > 2)
            {
                Plan(path,rotation,upperRotation,lead);
                Routed.Add(_cabin, this);
            }
            _cabin.NetworkAssignedGroup = _group;
            // Cargo and 914 include a map-specific return to Level 0 after a few seconds.
            if (chamber.TryGetComponent<ElevatorAutoReturn>(out var autoReturn))
                autoReturn.enabled = false;
            if (!replace && cab.assetId == 2731931609u)
                _leaves = new CabinLeaves(chamber.transform);
            if (!replace)
            {
                if(_settings.Initial>=0)
                {
                    ChamberField("_randomInitialDestination").SetValue(_cabin,false);
                    // No previous landing: native StartSequence docks directly instead of running an empty trip.
                    ChamberField("<PreviousLevel>k__BackingField").SetValue(_cabin,-1);
                    _cabin.Network_syncDestinationLevel=(byte)_settings.Initial;
                }
                Activate(_cabin);
            }
            if (_stable) SpawnRideFrame(_cabin);
            _leaves?.SpawnSliders();
            if (_use914)
            {
                _innerOffset = new Vector3(0f, 0f, -.07f) - offset;
                var source = Model(820519043u, "914 Door").GetComponent<DoorVariant>();
                if (!source) throw new InvalidDataException("914 Door 缺少原生门控制器。");
                _inner = Object.Instantiate(source, chamber.transform.TransformPoint(_innerOffset), rotation);
                foreach (var collider in _inner.GetComponentsInChildren<Collider>(true))
                    _innerDoorColliders[collider] = collider.enabled;
                _inner.NetworkTargetState = DockedOpen(chamber.transform.position);
                NetworkServer.Spawn(_inner.gameObject);
                if (_inner.netId != 0 && NetworkServer.spawned.TryGetValue(_inner.netId, out var net) && net == _inner.netIdentity)
                    Logger.Info($"[NativeLift] group={_group} 914 Door net={_inner.netId}");
                else throw new InvalidOperationException("914 内门未完成网络注册。");
            }
            Control=new API.Elevators.Elevator(this,_cabin,_doors,_settings);
            NativeLiftPanelRouter.Register(_cabin, this);
            // Keep the three native ElevatorPanels unobstructed. Even the demo waits for user input.
            _smoothing = smoothing;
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

    // Gate A's original leaves both start at local X=0 and slide along their common
    // parent axis. Keep the Animator component: the native sequence calls SetBool on it.
    private sealed class CabinLeaves
    {
        private readonly Transform _left, _right;
        private readonly Vector3 _leftOpen, _rightOpen;
        private readonly (Collider collider, bool enabled)[] _colliders;
        private readonly Animator _animator;
        private const float Travel = .98f;
        private const float Duration = 1.5f;
        private float _progress;
        private PrimitiveObjectToy? _a, _b;
        internal bool Closed => _a && _b && _progress == 0f;
        internal bool Sliding => _progress > 0f && _progress < 1f;
        internal bool At(bool open) => _progress == (open ? 1f : 0f);
        internal float Offset => Mathf.SmoothStep(0f, Travel, _progress);

        internal CabinLeaves(Transform cabin)
        {
            var frame = cabin.Find("Internal_EvelDoorDouble");
            if (!frame || !frame.TryGetComponent(out _animator) ||
                !(_left = frame.Find("Door_Left")) || !(_right = frame.Find("Door_Right")))
                throw new InvalidOperationException("Gate A 缺少原生内门或动画控制器。");
            _leftOpen = _left.localPosition + Vector3.right * Travel;
            _rightOpen = _right.localPosition - Vector3.right * Travel;
            _colliders = _left.GetComponentsInChildren<Collider>(true)
                .Concat(_right.GetComponentsInChildren<Collider>(true))
                .Distinct().Select(c => (c, c.enabled)).ToArray();
            // Stop the first reverse clip before activation and before Mirror takes its
            // initial snapshot. Retain the Animator for native SetInnerDoor calls.
            ParkNativeDoors();
        }

        internal string ServerState => $"serverNativeX={_left.localPosition.x:F3}/{_right.localPosition.x:F3} animator={_animator.enabled} sliderX={Offset:F3}";

        private bool _collisionsEnabled = true;
        internal void SetTravelCollisions(bool enabled)
        {
            // ParkNativeDoors disables the animator, so only we drive these leaves.
            if (_collisionsEnabled == enabled) return;
            _collisionsEnabled = enabled;
            foreach (var (collider, wasEnabled) in _colliders)
                if (collider && wasEnabled) collider.enabled = enabled;
        }

        private void ParkNativeDoors()
        {
            _animator.enabled = false;
            _left.localPosition = _leftOpen;
            _right.localPosition = _rightOpen;
        }

        internal void SpawnSliders()
        {
            if (_animator.enabled || _left.localPosition != _leftOpen || _right.localPosition != _rightOpen)
                ParkNativeDoors();
            CreatePanel(ref _a, 1);
            CreatePanel(ref _b, -1);
        }

        private void CreatePanel(ref PrimitiveObjectToy? slot, int side)
        {
            var toy = slot = Object.Instantiate(PrefabManager.PrimitiveObject);
            toy.name = $"LiftSlider_{_left.parent.parent.GetComponent<NetworkIdentity>().netId}_{side}";
            toy.NetworkPrimitiveType = PrimitiveToyType.Cube;
            toy.NetworkPrimitiveFlags = PrimitiveFlags.Visible | PrimitiveFlags.Collidable;
            toy.NetworkMaterialColor = new Color(.23f,.26f,.29f,1f);
            toy.NetworkIsStatic = false;
            toy.NetworkMovementSmoothing = byte.MaxValue;
            toy.syncInterval = .033f;
            toy.transform.localScale = new Vector3(.98f,2.72f,.10f);
            Place(toy,side);
            NetworkServer.Spawn(toy.gameObject);
            if (toy.netId == 0 || !NetworkServer.spawned.ContainsKey(toy.netId))
                throw new InvalidOperationException("独立内门未完成网络注册。");
        }

        // Keep toy network roots separate. Derive world poses from the cabin frame,
        // 14 cm inboard of the parked leaves so the two sets never overlap.
        private void Place(PrimitiveObjectToy toy, int side)
        {
            var frame = _left.parent;
            var pos = frame.TransformPoint(new Vector3(side * (.49f + Offset), 1.39f, -.04f));
            toy.transform.SetPositionAndRotation(pos,frame.rotation);
            toy.NetworkPosition = pos;
        }

        internal void Release()
        {
            try { Remove(_a); }
            finally { Remove(_b); }
        }
        internal IEnumerable<uint> NetworkIds()
        {
            if (_a) yield return _a!.netId;
            if (_b) yield return _b!.netId;
        }

        internal void Tick(bool open, bool moved)
        {
            float next = Mathf.MoveTowards(_progress, open ? 1f : 0f, Time.deltaTime / Duration);
            if (!moved && next == _progress) return;
            _progress = next;
            if (_a) Place(_a!,1);
            if (_b) Place(_b!,-1);
        }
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
        door.position = cabin.position + cabin.rotation * _innerOffset;
        door.rotation = cabin.rotation;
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

    private void SendStablePoses(ElevatorChamber cab, bool travelling, SpawnMessage pose,
        NetworkIdentity? inner, SpawnMessage door)
    {
        var toy = _rideFrame!;
        var frame = toy.netIdentity;
        // The final rotation may have stopped changing well before arrival.
        // Always include both fields for clients that skipped the intermediate poses.
        toy.SetSyncVarDirtyBit(3UL);
        using var owner = NetworkWriterPool.Get();
        using var observers = NetworkWriterPool.Get();
        SerializeDelta(frame, false, owner, observers);
        var update = new EntityStateMessage { netId = frame.netId, payload = observers.ToArraySegment() };
        if (update.payload.Count == 0) throw new InvalidOperationException("电梯移动参考系未生成同步数据。");

        foreach (var conn in cab.netIdentity.observers.Values)
        {
            if (!conn.isReady || !conn.identity) continue;
            bool hasFrame = frame.observers.ContainsKey(conn.connectionId);
            // A closed cabin is stationary in this client's local coordinates.
            // Remote FPC data stays relative to the same waypoint ID. The server
            // and spectators continue to use the real continuous trajectory.
            if (travelling && hasFrame && Player.Get(conn.identity) is { } player &&
                _routeRiderOffsets.TryGetValue(player, out var rider) &&
                ReferenceEquals(player.RoleBase, rider.Role) && player.IsAlive &&
                !rider.Role.FpcModule.Noclip.RecentlyActive &&
                rider.Role.FpcModule.RelativePosition.WaypointId == _frameId)
                continue;
            SendPose(conn, pose, inner, door);
            if (hasFrame) conn.Send(update, Channels.Reliable);
        }
    }

    private Vector3 _last, _previous;
    private Quaternion _previousRotation;
    private float _thresholdSq;
    private int _packets, _samples;
    private bool _settling, _ready, _lower, _upper;
    private byte _smoothing;
    private bool _highRate;

    // Normalized heights sampled from a paired native car at eighths of a ride.
    // Mirror the second half so direction changes never alter docking alignment.
    private static readonly AnimationCurve OutsideCurve = new(
        new Keyframe(0f, 0f, .26f, .26f),
        new Keyframe(.125f, .0387f, .39f, .39f),
        new Keyframe(.25f, .1046f, .72f, .72f),
        new Keyframe(.375f, .2439f, 1.69f, 1.69f),
        new Keyframe(.5f, .5f, 2.45f, 2.45f));

    internal void EndMotion()
    {
        if (!_highRate) return;
        _highRate = false;
        NativeLiftCadence.Release();
    }

    // Sample after native Update. Do not smooth a second time or forward the
    // previous frame's pose while the game is already moving the passengers.
    internal void SyncAfterMovement()
    {
        // LateUpdate runs after all cabins' Update calls, even on the last ride.
        ReleaseCandidates();
        var cab = _cabin;
        if (_disposed || !cab || !_doors[0] || !_doors[1] || !NetworkServer.active)
        {
            EndMotion();
            ClearRouteRiders();
            return;
        }
        var id = cab!.netIdentity;
        if (!id || id.netId == 0) { EndMotion(); return; }
        Control.Tick();
        Vector3 pos = cab.transform.position;
        var rotation = cab.transform.rotation;
        bool idleOpen = _lower || _upper;
        if (cab.CurSequence == ElevatorChamber.ElevatorSequence.Ready && _ready &&
            _lower == _doors[0].TargetState && _upper == _doors[1].TargetState &&
            !_settling && !_highRate &&
            _routeRiderOffsets.Count == 0 && _riders.Count == 0 &&
            pos.Equals(_previous) && rotation.Equals(_previousRotation) &&
            (_leaves == null || _leaves.At(idleOpen)) &&
            (!_inner || _inner!.TargetState == idleOpen &&
                (idleOpen ? _inner.GetExactState() >= .999f : _inner.GetExactState() <= .001f)))
        {
            NativeLiftMetrics.Idle();
            return;
        }
        // Arrival can open the doors before the last waypoint notification.
        // Release first so disembarking cannot trigger recovery.
        bool travelling = cab.CurSequence is ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving;
        if (!travelling) ClearRouteRiders();
        else if (_riders.Count != 0) RecoverEscapedRiders(cab);
        bool turning = !rotation.Equals(_previousRotation);
        _previousRotation = rotation;
        bool moved = turning || !pos.Equals(_previous);
        _previous = pos;
        // Hold through the last, stationary pose so it can flush before reverting.
        if (_highRate && ((!moved && !_settling) || !NativeLiftCadence.Available))
            EndMotion();
        if (moved && !_settling && !_highRate && _smoothing == byte.MaxValue)
            _highRate = NativeLiftCadence.Acquire();
        if (_leaves != null || _inner)
        {
            _leaves?.SetTravelCollisions(!travelling);
            // The native 914 door can also change its colliders during animation.
            foreach (var (collider, wasEnabled) in _innerDoorColliders)
            {
                bool enabled = !travelling && wasEnabled;
                if (collider && collider.enabled != enabled) collider.enabled = enabled;
            }
            bool open = DockedOpen(pos);
            _leaves?.Tick(open, moved);
            if (_inner)
            {
                if (moved && _route == null) _inner!.transform.SetPositionAndRotation(pos + rotation * _innerOffset, rotation);
                if (_inner!.TargetState != open) _inner.NetworkTargetState = open;
            }
        }
        bool sendBody = _stable ? moved || _settling :
            turning || (moved ? (pos-_last).sqrMagnitude > _thresholdSq : _settling);
        if (id.observers.Count > 0 && sendBody)
        {
            var pose = Pose(id);
            var inner = _inner ? _inner!.netIdentity : null;
            var door = inner ? Pose(inner!) : default;
            if (_stable)
                SendStablePoses(cab, travelling, pose, inner, door);
            else
            {
                double now = Time.unscaledTimeAsDouble;
                int nearHz = ProjectMER.Singleton.Config?.NativeLiftObserverHz ?? 0;
                foreach (var conn in id.observers.Values)
                {
                    if (!conn.isReady || !conn.identity) continue;
                    bool passenger = Player.Get(conn.identity) is { } rider && _routeRiderOffsets.ContainsKey(rider);
                    if (!_schedule.Due(conn.connectionId, conn.identity.netId,
                            (conn.identity.transform.position - pos).sqrMagnitude, now, !moved, passenger ? 0 : nearHz)) continue;
                    SendPose(conn, pose, inner, door);
                }
            }
            _samples++;
        }
        if (!moved && _settling) _schedule.Reset();
        if (sendBody) _last = pos;
        _settling = moved;
        if (_lower != _doors[0].TargetState || _upper != _doors[1].TargetState ||
            _ready != cab.IsReadyForUserInput)
        {
            _lower = _doors[0].TargetState;
            _upper = _doors[1].TargetState;
            _ready = cab.IsReadyForUserInput;
            var locks = cab.ActiveLocksAnyDoors;
            string inner = _inner ? $"914/{_inner!.TargetState}" : _leaves?.ServerState ?? "native";
            Logger.Info($"[Lift7779] group={_group} net={id.netId} Y={pos.y:F2} lower={_lower} upper={_upper} ready={_ready} locks={locks} inner={inner} smoothing={_smoothing} frames={_samples} poses={_packets} panels={Inventory().Bound}");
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

    private void FitGateHeadroom(ElevatorDoor lower, float rise)
    {
        if (lower.gameObject.activeInHierarchy || lower.Group != _group)
            throw new InvalidOperationException("Expected a staged Gate A lower door");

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
            float reduction=y+h-(rise-.05f);
            if(reduction>=2*h)throw new InvalidOperationException("Unexpected lintel shape");
            size[axis]-=reduction/Mathf.Abs(world.y);
            center[axis]-=.5f*reduction/world.y;
            box.center=center;
            box.size=size;


        }

    }

    // The TargetPosition getter depends on Awake. The serialized docking offset is
    // already available under the inactive stage. Both halves must meet exactly.
    private static FieldInfo? Point(string name)
    {
        var field = typeof(ElevatorDoor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return field?.FieldType == typeof(Vector3) ? field : null;
    }

    private static readonly FieldInfo? GroupField = typeof(ElevatorDoor).GetField("_group", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo? Target = Point("_targetPosition");
    private static readonly FieldInfo? Top = Point("_topPosition");
    private static readonly FieldInfo? Bottom = Point("_bottomPosition");

    private void FitTravel(ElevatorDoor door, Vector3 span)
    {
        if (door.gameObject.activeInHierarchy || door.Group != _group || door.transform.lossyScale != Vector3.one)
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
        Control?.Release();
        ClearRouteRiders();
        ReleaseCandidates();
        EndMotion();
        if (_cabin is not null) { Routed.Remove(_cabin); NativeLiftPanelRouter.Unregister(_cabin); }
        if(_settings.Mode=="ReplaceNative")
        {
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
            try { Remove(_rideFrame); _leaves?.Release(); Remove(_inner); }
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
