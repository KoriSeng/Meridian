namespace Meridian.Testing;

/// <summary>
/// Deterministic <see cref="TimeProvider"/> for workflow tests. Timers are
/// fired synchronously when time advances.
/// </summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<FakeTimer> _timers = new();
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public void SetUtcNow(DateTimeOffset value)
    {
        lock (_gate)
        {
            _utcNow = value.ToUniversalTime();
        }

        FireDueTimers();
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(delta),
                "Time cannot be advanced backwards.");
        }

        SetUtcNow(GetUtcNow() + delta);
    }

    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new FakeTimer(this, callback, state, dueTime, period);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    private void FireDueTimers()
    {
        List<FakeTimer> due;
        lock (_gate)
        {
            var now = _utcNow;
            due = _timers.Where(timer => timer.IsDue(now)).ToList();
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly FakeTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private TimeSpan _period;
        private DateTimeOffset? _dueAt;
        private bool _disposed;

        public FakeTimer(
            FakeTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            _period = period;
            _dueAt = ComputeDueAt(owner.GetUtcNow(), dueTime);
        }

        public bool IsDue(DateTimeOffset now) =>
            !_disposed && _dueAt.HasValue && _dueAt.Value <= now;

        public void Fire()
        {
            if (_disposed)
            {
                return;
            }

            _callback(_state);

            lock (_owner._gate)
            {
                if (_period > TimeSpan.Zero)
                {
                    _dueAt = _owner._utcNow + _period;
                }
                else
                {
                    _dueAt = null;
                }
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                if (_disposed)
                {
                    return false;
                }

                _period = period;
                _dueAt = ComputeDueAt(_owner._utcNow, dueTime);
                return true;
            }
        }

        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private static DateTimeOffset? ComputeDueAt(
            DateTimeOffset now,
            TimeSpan dueTime)
        {
            if (dueTime == Timeout.InfiniteTimeSpan || dueTime < TimeSpan.Zero)
            {
                return null;
            }

            return now + dueTime;
        }
    }
}