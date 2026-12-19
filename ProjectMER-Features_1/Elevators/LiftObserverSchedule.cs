namespace ProjectMER.Features.Elevators;

// Only exterior poses are eligible. Rider transfers and sway use their own clock.
internal sealed class LiftObserverSchedule
{
    private readonly Dictionary<int, (uint Identity, double Due)> _next = new();
    private readonly int _phase;

    internal LiftObserverSchedule(int group) => _phase = group * 37;

    internal bool Due(int connection, uint identity, float distanceSquared, double now, bool critical, int nearHz = 0)
    {
        // Keep high-rate close-up motion intact even on a 240 Hz test server.
        if (critical || distanceSquared <= 40 * 40 && nearHz <= 0) return true;
        int hz = distanceSquared <= 40 * 40 ? Math.Clamp(nearHz,1,240) :
            distanceSquared <= 65 * 65 ? 30 : distanceSquared <= 100 * 100 ? 15 : 5;
        double period = 1d / hz;
        // Never delay a new observer, a reused connection, or a move into a closer tier.
        if (_next.TryGetValue(connection, out var slot) && slot.Identity == identity &&
            slot.Due > now && slot.Due - now <= period) return false;

        // Different observers and lifts get different time slots. Align to a fixed
        // clock to prevent frame rounding from lowering the effective sync rate.
        double phase = ((_phase + connection * 17) & 63) / 64d;
        double next = (Math.Floor(now * hz + phase) + 1 - phase) / hz;
        _next[connection] = (identity, next);
        return true;
    }

    internal void Reset() => _next.Clear();
}
