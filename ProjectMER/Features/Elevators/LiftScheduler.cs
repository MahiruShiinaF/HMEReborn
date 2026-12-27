using Mirror;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Server = LabApi.Features.Wrappers.Server;

namespace ProjectMER.Features.Elevators;

// The sorted list is bounded by the number of lift groups. Only its head is
// inspected per frame. Removal on wake avoids stale timer entries and callbacks.
internal sealed class LiftScheduler : MonoBehaviour
{
    private static LiftScheduler? _driver;
    private static readonly HashSet<NativeLiftRuntime> Active = new();
    private static readonly List<(NativeLiftRuntime Lift, float Time)> Timers = new();
    private static readonly List<NativeLiftRuntime> Work = new();
    private static readonly Dictionary<NetworkConnectionToClient, Eye> Eyes = new();
    private static readonly LiftBudget Budget = new();
    private static float _sampleAt;
    private static int _cursor;
    internal static int Pressure => Budget.Pressure;

    internal readonly record struct Eye(Player? Player, uint Identity, uint View, Vector3 Position);

    internal static Eye Observer(NetworkConnectionToClient connection)
    {
        var identity = connection.identity;
        if (Eyes.TryGetValue(connection, out var eye) && eye.Identity == identity.netId) return eye;
        var player = Player.Get(identity);
        var target = player?.CurrentlySpectating;
        var origin = target?.ReferenceHub.transform ?? identity.transform;
        return Eyes[connection] = new Eye(player, identity.netId, target?.ReferenceHub.netId ?? 0, origin.position);
    }

    internal static void Wake(NativeLiftRuntime lift)
    {
        if (!_driver)
            _driver = new GameObject("HMER.LiftScheduler").AddComponent<LiftScheduler>();
        Unschedule(lift);
        Active.Add(lift);
    }

    internal static void Sleep(NativeLiftRuntime lift, float deadline, int group)
    {
        if (!Active.Remove(lift)) return;
        // Spread fallback checks over half a second. Real deadlines always win.
        float now = Time.time;
        float shift = ((group * 37) & 63) / 128f;
        float audit = (Mathf.Floor((now - shift) * 2f) + 1f) * .5f + shift;
        float time = Mathf.Min(deadline, audit);
        int i = Timers.Count;
        while (i > 0 && Timers[i-1].Time < time) i--;
        Timers.Insert(i, (lift, time));
    }

    private static void Unschedule(NativeLiftRuntime lift)
    {
        for (int i = Timers.Count - 1; i >= 0; --i)
            if (Timers[i].Lift == lift) { Timers.RemoveAt(i); break; }
    }

    internal static void Remove(NativeLiftRuntime lift)
    {
        if (!Active.Remove(lift)) Unschedule(lift);
        if (Active.Count + Timers.Count != 0) return;
        if (_driver) Destroy(_driver!.gameObject);
        _driver = null;
        Budget.Reset();
        Eyes.Clear();
        _sampleAt = 0;
        _cursor = 0;
    }

    internal static bool AllowRemote(double overdue) => Budget.AllowRemote(overdue);
    internal static void Sent(int bytes) => Budget.Sent(bytes);
    internal static int ModelPressure(uint model) => Budget.ModelPressure(model);
    internal static void Learn(uint model, long ticks) => Budget.Learn(model, ticks);

    private void LateUpdate()
    {
        if (this != _driver) return;
        float now = Time.time;
        while (Timers.Count > 0 && Timers[Timers.Count-1].Time <= now)
        {
            int last = Timers.Count-1;
            var lift = Timers[last].Lift;
            Timers.RemoveAt(last);
            Active.Add(lift);
            lift.OnTimer();
        }
        if (Active.Count == 0) return;
        float clock = Time.unscaledTime;
        int tps = Mathf.Clamp(Server.MaxTps, 10, 240);
        Budget.Frame(Time.unscaledDeltaTime, tps);
        if (clock >= _sampleAt)
        {
            Budget.Sample(ClientSideToys.ClientSideToyManager.Backlog);
            _sampleAt = clock + .5f;
        }
        // Rotate priority for noncritical work. Never defer control or physics.
        Work.AddRange(Active);
        try
        {
            _cursor = (_cursor + 1) % Work.Count;
            int first = _cursor;
            for (int i = 0; i < Work.Count; ++i)
            {
                var lift = Work[(first+i) % Work.Count];
                try { lift.Step(); }
                catch (Exception ex) { lift.ReportFailure(ex); }
            }
        }
        finally
        {
            Eyes.Clear();
            Work.Clear();
            NativeLiftRuntime.ReleaseCandidates();
        }
    }
}
