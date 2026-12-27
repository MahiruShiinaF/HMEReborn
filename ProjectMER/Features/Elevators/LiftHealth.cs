using Interactables.Interobjects;
using Mirror;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Watch = System.Diagnostics.Stopwatch;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    private Watch? _clock;
    private float _watchAt, _retryFrameAt;
    private bool _forcePose;
    private int _sample;
    private long _routeTicks;
    private readonly HashSet<int> _refresh = new();
    private float _refreshUntil;

    internal void Refresh(Player player)
    {
        if (!_running || player.ConnectionToClient is not { } connection) return;
        _schedule.Forget(connection.connectionId);
        _refresh.Add(connection.connectionId);
        _refreshUntil = Time.unscaledTime + 3;
        Wake();
    }

    internal void OnTimer()
    {
        Sleeping = false;
        Profile?.Awake();
    }

    internal void Recovered()
    {
        if (Profile != null) Profile.Repairs++;
        _forcePose = true;
        _schedule.Reset();
        Wake();
    }

    // Resume the native clock rather than teleporting passengers, clearing locks
    // or writing a sequence phase. The normal native Update completes the trip.
    private void CheckHealth(ElevatorChamber cab, Vector3 pos, Quaternion rotation)
    {
        float now = Time.unscaledTime;
        if (now < _watchAt || !Custom) return;
        _watchAt = now + .5f;
        if (!cab.IsReady && Control.IsEnabled && !Control.IsLocked && cab.gameObject.activeInHierarchy)
        {
            if (!cab.enabled && cab.SequenceElapsed > _duration / _speed + 6f)
            {
                cab.enabled = true;
                Recovered();
            }
            if (cab.enabled && _clock is { IsRunning: false })
            {
                _clock.Start();
                Recovered();
            }
        }

        if (!cab.IsReady || !Control.IsEnabled || Control.IsLocked) return;
        if (_stable && !_rideFrame && now >= _retryFrameAt)
        {
            _retryFrameAt = now + 5;
            try { SpawnRideFrame(cab); }
            catch
            {
                Remove(_rideFrame);
                _rideFrame = null;
                throw;
            }
            Recovered();
        }
        if (_rideFrame && ((_rideFrame!.transform.position - (pos + rotation * _frameCenter)).sqrMagnitude > .0004f ||
            Quaternion.Angle(_rideFrame.transform.rotation, rotation) > .1f))
        {
            MoveRideFrame(pos, rotation);
            Recovered();
        }
        if (_inner && ((_inner!.transform.position - (pos + rotation * _innerOffset)).sqrMagnitude > .0004f ||
            Quaternion.Angle(_inner.transform.rotation, rotation) > .1f))
        {
            _inner.transform.SetPositionAndRotation(pos + rotation * _innerOffset, rotation);
            Recovered();
        }
    }

    // Measure the installed Mirror serializer, including the message id. Pose
    // headers have a fixed layout; only the waypoint payload varies in size.
    private static int _poseSize, _deltaHeader;
    private static int Size<T>(T value) where T : struct, NetworkMessage
    {
        using var writer = NetworkWriterPool.Get();
        NetworkMessages.Pack(value, writer);
        return writer.Position;
    }

    internal void Step()
    {
        if (!_running || _disposed) return;
        var profile = Profile;
        bool learn = _settling && (++_sample & 7) == 0;
        long start = profile != null || learn ? Watch.GetTimestamp() : 0;
        SyncAfterMovement();
        if (start == 0) return;
        long ticks = Watch.GetTimestamp() - start;
        if (profile != null) profile.Ticks += ticks;
        if (learn && _cabin) LiftScheduler.Learn(_cabin!.netIdentity.assetId, ticks + _routeTicks);
    }

    internal LiftProfile? Profile;
}

internal sealed class LiftProfile
{
    internal readonly string Name;
    private readonly double _start = Time.unscaledTimeAsDouble;
    private double _parkedAt = -1, _rest;
    internal long Ticks, Bytes;
    internal int Repairs, Checks;

    internal LiftProfile(string name, bool sleeping)
    {
        Name = name;
        if (sleeping) Sleep();
    }
    internal void Sleep() => _parkedAt = Time.unscaledTimeAsDouble;
    internal void Awake()
    {
        if (_parkedAt < 0) return;
        _rest += Time.unscaledTimeAsDouble - _parkedAt;
        _parkedAt = -1;
    }
    internal string Report()
    {
        Awake();
        double duration = Math.Max(.001, Time.unscaledTimeAsDouble - _start);
        return $"{Name} 插件耗时 {Ticks*1000d/Watch.Frequency:F2} ms 网络 {Bytes/1024d:F1} KiB 休眠 {_rest/duration:P0} 检查 {Checks} 恢复 {Repairs}";
    }
}
