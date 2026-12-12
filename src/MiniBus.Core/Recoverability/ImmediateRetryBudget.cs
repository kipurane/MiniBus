namespace MiniBus.Core.Recoverability;

/// <summary>Limits immediate retry decisions across all deliveries sharing this instance.</summary>
public sealed class ImmediateRetryBudget
{
    private readonly Lock _gate = new();
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;
    private long _started;
    private int _used;

    public ImmediateRetryBudget(int limit, TimeSpan window, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        _limit = limit;
        _window = window;
        _clock = timeProvider ?? TimeProvider.System;
    }

    internal bool TryAcquire()
    {
        lock (_gate)
        {
            var now = _clock.GetTimestamp();
            if (_used == 0 || _clock.GetElapsedTime(_started, now) >= _window)
            {
                _started = now;
                _used = 0;
            }

            if (_used >= _limit)
            {
                return false;
            }

            _used++;
            return true;
        }
    }
}
