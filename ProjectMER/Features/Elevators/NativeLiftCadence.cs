using Mirror;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

// Both settings are process-wide. Share one temporary override across all
// moving cabins; never write to server config or lower a faster server's rate.
internal static class NativeLiftCadence
{
    private static int _rides, _frames, _send, _hz;
    private static NetworkManager? _manager;

    internal static bool Available => NetworkServer.connections.Count is > 1 and <= 8;

    internal static bool Acquire()
    {
        if (!Available) return false;
        if (_rides > 0)
        {
            _rides++;
            return true;
        }

        int hz = Math.Min(ProjectMER.Singleton.Config?.NativeLiftMotionHz ?? 0, 240);
        var manager = NetworkManager.singleton;
        int frames = Application.targetFrameRate;
        if (!manager || frames < 30 || manager.sendRate < 30 ||
            hz <= Math.Max(frames, manager.sendRate)) return false;

        _manager = manager;
        _frames = frames;
        _send = manager.sendRate;
        _hz = hz;
        _rides = 1;
        manager.sendRate = hz;
        Application.targetFrameRate = hz;
        Logger.Info($"[NativeLift] motion rate {_frames}/{_send} -> {hz} Hz");
        return true;
    }

    internal static void Release()
    {
        if (_rides == 0 || --_rides != 0) return;
        // An admin or another plugin may have changed the rates meanwhile.
        if (_manager && _manager!.sendRate == _hz) _manager.sendRate = _send;
        if (Application.targetFrameRate == _hz) Application.targetFrameRate = _frames;
        _manager = null;
        Logger.Info($"[NativeLift] motion ended, frame target={Application.targetFrameRate}, Mirror={NetworkManager.singleton?.sendRate}");
    }
}
