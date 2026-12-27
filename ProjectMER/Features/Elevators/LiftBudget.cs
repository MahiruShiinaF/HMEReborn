using System.Diagnostics;

namespace ProjectMER.Features.Elevators;

// One shared budget for exterior motion only. A deferred pose is superseded
// by the next live pose, never enqueued as an obsolete reliable packet.
internal sealed class LiftBudget
{
    private readonly Dictionary<uint, (double Cost, int Samples)> _models = new();
    private float _load;
    private int _bytes, _remaining, _deferred, _reserved;
    internal int Pressure { get; private set; }

    internal void Frame(float delta, int tps)
    {
        _load += (Math.Min(3f, delta * tps) - _load) * .08f;
        _reserved = 0;
        _remaining = Math.Max(2048, (800000 >> Pressure) / tps);
    }

    internal bool AllowRemote(double overdue)
    {
        if (_remaining > _reserved || overdue >= .1)
        {
            // Selection precedes serialization. Charge an estimated triplet
            // now and reconcile against the real serialized sizes on send.
            _reserved += 192;
            return true;
        }
        _deferred++;
        return false;
    }

    internal void Sent(int bytes)
    {
        _reserved = 0;
        _bytes += bytes;
        _remaining -= bytes;
    }

    // Half-second windows. Require headroom before stepping back up.
    internal void Sample(int backlog)
    {
        if (_load > 1.45f || backlog > 12000 || _bytes > 400000 || _deferred > 300)
            Pressure = 2;
        else if (_load > 1.15f || backlog > 4000 || _bytes > 160000 || _deferred > 60)
            Pressure = 1;
        else if (_load < 1.07f && backlog < 3000 && _bytes < 125000 && _deferred < 20)
            Pressure = Math.Max(0, Pressure - 1);
        _bytes = _deferred = 0;
    }

    internal void Learn(uint model, long ticks)
    {
        var (cost, n) = _models.TryGetValue(model, out var previous) ? previous : default;
        double us = Math.Min(2000, ticks * 1e6 / Stopwatch.Frequency);
        _models[model] = (cost + (us-cost) / Math.Min(32,n+1), Math.Min(32,n+1));
    }

    internal int ModelPressure(uint model) =>
        Pressure == 1 && _models.TryGetValue(model, out var m) && m.Samples >= 16 && m.Cost > 150
            ? 2 : Pressure;

    internal void Reset()
    {
        _models.Clear();
        _load = 0;
        Pressure = _bytes = _remaining = _deferred = 0;
    }
}
