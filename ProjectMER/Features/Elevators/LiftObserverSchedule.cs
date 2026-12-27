namespace ProjectMER.Features.Elevators;

// Only exterior poses are eligible. Rider transfers and sway use their own clock.
internal sealed class LiftObserverSchedule
{
    private readonly Dictionary<int, (uint Identity, uint View, int Hz, double Due)> _next = new();
    private readonly int _phase;

    internal LiftObserverSchedule(int group) => _phase = group * 37;

    private readonly Func<double,bool>? _allow;
    internal LiftObserverSchedule(int group, Func<double,bool> allow) : this(group) => _allow = allow;

    internal bool Due(int connection, uint identity, float distanceSquared, double now, bool critical,
        int nearHz = 0, int pressure = 0, uint view = 0)
    {
        int hz = distanceSquared <= 225 ? Math.Clamp(nearHz, 0, 240) :
            distanceSquared <= 1600 ? 30 : distanceSquared <= 4225 ? 15 :
            distanceSquared <= 10000 ? 5 : 2;
        if (distanceSquared > 225) hz = Math.Max(1, hz >> pressure);
        if (critical || hz == 0)
        {
            _next.Remove(connection);
            return true;
        }
        double period = 1d / hz;
        if (_next.TryGetValue(connection, out var slot) && slot.Identity == identity &&
            slot.View == view && slot.Hz >= hz)
        {
            if (slot.Due > now) return false;
            if (distanceSquared > 225 && _allow != null && !_allow(now - slot.Due)) return false;
        }

        // Different observers and lifts get different time slots. Align to a fixed
        // clock to prevent frame rounding from lowering the effective sync rate.
        double phase = ((_phase + connection * 17) & 63) / 64d;
        double next = (Math.Floor(now * hz + phase) + 1 - phase) / hz;
        _next[connection] = (identity, view, hz, next);
        return true;
    }

    internal void Forget(int connection) => _next.Remove(connection);
    internal void Reset() => _next.Clear();
}
