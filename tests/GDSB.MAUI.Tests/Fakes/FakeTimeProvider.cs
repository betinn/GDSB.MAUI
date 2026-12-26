namespace GDSB.MAUI.Tests.Fakes
{
    // Relógio e temporizadores na mão do teste.
    internal sealed class FakeTimeProvider : TimeProvider
    {
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _now = new(2030, 1, 15, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        /// <summary>O tempo passa e cada temporizador vencido dispara na sua hora.</summary>
        public void Advance(TimeSpan by)
        {
            var target = _now + by;
            while (_timers.Where(t => t.DueAt <= target).OrderBy(t => t.DueAt).FirstOrDefault() is { } timer)
            {
                _now = timer.DueAt!.Value;
                timer.Fire();
            }

            _now = target;
        }

        /// <summary>O relógio pula sem temporizador disparar: máquina suspensa ou hora ajustada.</summary>
        public void Jump(TimeSpan by) => _now += by;

        private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? DueAt { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                return true;
            }

            public void Fire()
            {
                DueAt = null;
                callback(state);
            }

            public void Dispose() => DueAt = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
