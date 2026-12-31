namespace GDSB.MAUI.Tests.Fakes
{
    // Relógio e temporizadores na mão do teste. O código sob teste pode armá-los de outra thread.
    internal sealed class FakeTimeProvider : TimeProvider
    {
        // Os callbacks rodam fora dele: podem esperar por algo que também precisa do relógio.
        private readonly Lock _gate = new();
        private readonly List<FakeTimer> _timers = [];
        private readonly SemaphoreSlim _armed = new(0);
        private DateTimeOffset _now = new(2030, 1, 15, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
                return _now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state);
            lock (_gate)
            {
                timer.Change(dueTime, period);
                _timers.Add(timer);
            }

            return timer;
        }

        public bool HasArmedTimer => ArmedTimerCount > 0;

        public int ArmedTimerCount
        {
            get
            {
                lock (_gate)
                    return _timers.Count(t => t.DueAt is not null);
            }
        }

        /// <summary>Espera o próximo temporizador ser armado. Cada armação é entregue a uma espera só.</summary>
        public Task<bool> TimerArmedAsync(TimeSpan ceiling) => _armed.WaitAsync(ceiling);

        /// <summary>O tempo passa e cada temporizador vencido dispara na sua hora.</summary>
        public void Advance(TimeSpan by)
        {
            var target = GetUtcNow() + by;
            while (TakeDue(target) is { } timer)
                timer.Fire();
        }

        /// <summary>O relógio pula sem temporizador disparar: máquina suspensa ou hora ajustada.</summary>
        public void Jump(TimeSpan by)
        {
            lock (_gate)
                _now += by;
        }

        /// <summary>A hora é ajustada, mas os temporizadores seguem contando o tempo que passa.</summary>
        public void AdjustClock(TimeSpan by)
        {
            lock (_gate)
            {
                _now += by;
                foreach (var timer in _timers)
                    timer.DueAt += by;
            }
        }

        // Sem temporizador vencido, o relógio chega ao destino.
        private FakeTimer? TakeDue(DateTimeOffset target)
        {
            lock (_gate)
            {
                var timer = _timers.Where(t => t.DueAt <= target).OrderBy(t => t.DueAt).FirstOrDefault();
                _now = timer?.DueAt ?? target;
                if (timer is not null)
                    timer.DueAt = null;

                return timer;
            }
        }

        private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? DueAt { get; set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._gate)
                {
                    DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                    if (DueAt is not null)
                        owner._armed.Release();
                }

                return true;
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (owner._gate)
                    DueAt = null;
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
