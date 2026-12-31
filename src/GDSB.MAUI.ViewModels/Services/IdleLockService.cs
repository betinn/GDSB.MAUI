using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    // Um temporizador só, armado para o próximo vencimento. Como as páginas do cofre são transient,
    // voltar para a tela inicial derruba o ViewModel (e o Profile e a senha que ele segurava).
    public sealed class IdleLockService : IIdleLockService, IDisposable
    {
        private const int HomeAttempts = 3;
        private static readonly TimeSpan HomeRetryInterval = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan ScreenOffTolerance = TimeSpan.FromSeconds(30);

        // O Android 14 segura os avisos de um app parado e pode entregá-los logo depois da volta.
        private static readonly TimeSpan LateNoticeWindow = TimeSpan.FromSeconds(10);

        // Acerto automático da hora: não é o relógio mudado por alguém.
        private static readonly TimeSpan ClockCorrection = TimeSpan.FromMinutes(1);

        // Dá para escolher a pasta com calma, mas um seletor esquecido aberto não segura o cofre.
        private static readonly TimeSpan PauseLimit = TimeSpan.FromMinutes(15);

        private readonly INavigationService _navigationService;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly TimeProvider _timeProvider;
        private readonly ITimer _timer;

        // Seletores do sistema abertos agora.
        private readonly HashSet<IdlePause> _pauses = [];

        private DateTimeOffset _lastActivity;
        private DateTimeOffset? _screenOffSince;

        // A última ida ao segundo plano e a volta dela; _wokeAt é nulo enquanto não voltou.
        private DateTimeOffset _sleptAt;
        private DateTimeOffset? _wokeAt;
        private bool _isInBackground;
        private bool _isLocking;
        private bool _hasSession;

        // A sessão já acabou, mas a tela inicial ainda não veio.
        private bool _isHomePending;
        private PendingOpening? _opening;
        private LockNotice? _notice;

        public IdleLockService(
            INavigationService navigationService,
            IVaultSessionService vaultSessionService,
            IUiDispatcher uiDispatcher,
            TimeProvider timeProvider)
        {
            _navigationService = navigationService;
            _vaultSessionService = vaultSessionService;
            _timeProvider = timeProvider;
            _timer = timeProvider.CreateTimer(
                _ => uiDispatcher.Post(() => EvaluateAsync(userIsBack: false)), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _vaultSessionService.Changed += OnSessionChanged;
        }

        public event EventHandler<LockingEventArgs>? Locking;

        public event EventHandler? ActivityNoticed;

        public bool IsLockPending => _isLocking || DueReason() is not null;

        // As regras de quem está aberto, ou de quem está para abrir.
        private VaultSettings? Watched => _vaultSessionService.IsOpen ? _vaultSessionService.Settings : _opening?.Settings;

        public void NotifyActivity()
        {
            if (_isLocking)
                return;

            if (_isHomePending)
            {
                _ = RetryHomeAsync();
                return;
            }

            if (Watched is null)
                return;

            // Vencido sem o temporizador ter disparado (máquina suspensa): o toque não renova.
            if (DueReason() is not null)
            {
                Schedule();
                return;
            }

            _lastActivity = _timeProvider.GetUtcNow();

            // Uma abertura em andamento também renova a contagem, mas ainda não há cofre em uso.
            if (_vaultSessionService.IsOpen)
                ActivityNoticed?.Invoke(this, EventArgs.Empty);
        }

        public void OnSleep()
        {
            _isInBackground = true;
            _sleptAt = _timeProvider.GetUtcNow();
            _wokeAt = null;
        }

        public Task OnResumeAsync()
        {
            if (_isInBackground)
                _wokeAt = _timeProvider.GetUtcNow();

            _isInBackground = false;
            return EvaluateAsync(userIsBack: true);
        }

        public Task OnWindowCreatedAsync()
        {
            _isInBackground = false;

            // A janela nova já nasce na tela de senha.
            _isHomePending = false;

            if (!_vaultSessionService.IsOpen || _isLocking)
                return Task.CompletedTask;

            return LockAsync(LockReason.WindowRecreated, userIsBack: true, returnsHome: false);
        }

        public void NotifyScreenOff()
        {
            if (Watched is null)
                return;

            _screenOffSince ??= _timeProvider.GetUtcNow();
            Schedule();
        }

        public Task NotifyScreenOnAsync(bool screenOffWasMissed = false)
        {
            // Sem o aviso de que apagou, o tempo fora conta desde que o app saiu da frente.
            if (screenOffWasMissed && CountsTimeAway() && Watched is not null
                && (_screenOffSince is null || _sleptAt < _screenOffSince))
                _screenOffSince = _sleptAt;

            if (_screenOffSince is { } since && !IsScreenOffExpired(since, _timeProvider.GetUtcNow()))
                _screenOffSince = null;

            return EvaluateAsync(userIsBack: true);
        }

        public IDisposable PauseIdleCount()
        {
            var pause = new IdlePause(this, _timeProvider.GetUtcNow());
            _pauses.Add(pause);
            Schedule();
            return pause;
        }

        public IPendingOpening TrackOpening()
        {
            AssumeInFront();
            _opening = new PendingOpening(this);
            return _opening;
        }

        public LockNotice? TakeNotice()
        {
            var notice = _notice;
            _notice = null;
            return notice;
        }

        public void Dispose()
        {
            _vaultSessionService.Changed -= OnSessionChanged;
            _timer.Dispose();
        }

        private void OnSessionChanged(object? sender, EventArgs e)
        {
            if (_vaultSessionService.IsOpen)
            {
                if (!_hasSession)
                    StartWatching();

                _lastActivity = _timeProvider.GetUtcNow();
                _notice = null;
            }
            else
            {
                _screenOffSince = null;
                _pauses.Clear();
            }

            _hasSession = _vaultSessionService.IsOpen;
            Schedule();
        }

        // Em segundo plano, ou recém-voltado de uma ausência maior que a tolerância.
        private bool CountsTimeAway() =>
            _isInBackground
            || (_wokeAt is { } wokeAt
                && _timeProvider.GetUtcNow() - wokeAt <= LateNoticeWindow
                && IsScreenOffExpired(_sleptAt, wokeAt));

        // A tela pode ter apagado, ou o app saído da frente, com a abertura em andamento: isso continua
        // valendo para o cofre que acabou de abrir.
        private void StartWatching()
        {
            if (_opening is null)
                AssumeInFront();

            _isHomePending = false;
            _opening = null;
            _pauses.Clear();
        }

        // Quem mandou abrir está na frente da tela, mesmo que a plataforma não tenha avisado a volta.
        private void AssumeInFront()
        {
            _isInBackground = false;
            _wokeAt = null;
            _screenOffSince = null;
        }

        // Com o app em segundo plano nada navega: a volta avalia de novo.
        private async Task EvaluateAsync(bool userIsBack)
        {
            if (_isInBackground || _isLocking)
                return;

            if (_isHomePending)
                await RetryHomeAsync();
            else if (_vaultSessionService.IsOpen && DueReason() is { } reason)
                await LockAsync(reason, userIsBack, returnsHome: true);
            else
                Schedule();
        }

        private async Task LockAsync(LockReason reason, bool userIsBack, bool returnsHome)
        {
            _isLocking = true;
            try
            {
                var file = _vaultSessionService.File;
                var args = new LockingEventArgs();
                Locking?.Invoke(this, args);

                try
                {
                    await args.WhenReadyAsync();
                }
                catch (Exception)
                {
                    // Uma preparação que falhou não pode deixar o cofre aberto.
                }

                // Outra abertura durante a espera não é a sessão que venceu.
                if (!_vaultSessionService.IsOpen || !ReferenceEquals(_vaultSessionService.File, file))
                    return;

                _notice = new LockNotice(
                    reason, _vaultSessionService.Settings.AutoLockMinutes, userIsBack, file, args.SaveAsInterrupted);
                _vaultSessionService.Clear();

                if (returnsHome)
                    await ReturnHomeAsync();
            }
            finally
            {
                _isLocking = false;
            }
        }

        private async Task RetryHomeAsync()
        {
            _isLocking = true;
            try
            {
                await ReturnHomeAsync();
            }
            finally
            {
                _isLocking = false;
            }
        }

        // Enquanto a navegação falhar o cofre segue à mostra: a pendência fica até ela dar certo.
        private async Task ReturnHomeAsync()
        {
            _isHomePending = true;
            var attempt = 0;
            while (_isHomePending && attempt < HomeAttempts)
            {
                attempt++;
                try
                {
                    await _navigationService.GoHomeAsync();
                    _isHomePending = false;
                }
                catch (Exception)
                {
                    if (attempt < HomeAttempts)
                        await Task.Delay(HomeRetryInterval, _timeProvider);
                }
            }
        }

        private LockReason? DueReason()
        {
            if (Watched is not { } settings)
                return null;

            var now = _timeProvider.GetUtcNow();
            if (_screenOffSince is { } since && IsScreenOffExpired(since, now))
                return LockReason.ScreenOff;

            if (settings.AutoLockEnabled && !(PausedUntil > now)
                && (_lastActivity - now > ClockCorrection || now - _lastActivity >= TimeSpan.FromMinutes(settings.AutoLockMinutes)))
                return LockReason.Idle;

            return null;
        }

        // Relógio que andou para trás conta como vencido.
        private static bool IsScreenOffExpired(DateTimeOffset since, DateTimeOffset now) =>
            now < since || now - since > ScreenOffTolerance;

        private void Schedule()
        {
            var next = NextDeadline();
            if (next is null)
            {
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }

            var wait = next.Value - _timeProvider.GetUtcNow();
            var minimum = TimeSpan.FromMilliseconds(1);
            _timer.Change(wait > minimum ? wait : minimum, Timeout.InfiniteTimeSpan);
        }

        private DateTimeOffset? NextDeadline()
        {
            if (!_vaultSessionService.IsOpen)
                return null;

            var settings = _vaultSessionService.Settings;
            DateTimeOffset? idle = settings.AutoLockEnabled
                ? _lastActivity + TimeSpan.FromMinutes(settings.AutoLockMinutes)
                : null;

            if (idle < PausedUntil)
                idle = PausedUntil;

            // Um instante além da tolerância: "até 30 s" ainda não bloqueia.
            DateTimeOffset? screenOff = _screenOffSince + ScreenOffTolerance + TimeSpan.FromMilliseconds(1);

            if (idle is null || screenOff < idle)
                return screenOff;

            return idle;
        }

        private DateTimeOffset? PausedUntil =>
            _pauses.Count == 0 ? null : _pauses.Max(pause => pause.StartedAt) + PauseLimit;

        private void Release(IdlePause pause)
        {
            if (!_pauses.Remove(pause) || _pauses.Count > 0)
                return;

            // Uma pausa que passou do limite não prova que há alguém por perto.
            var now = _timeProvider.GetUtcNow();
            if (now < pause.StartedAt + PauseLimit)
                _lastActivity = now;

            Schedule();
        }

        private void EndOpening(PendingOpening opening)
        {
            if (!ReferenceEquals(_opening, opening))
                return;

            _opening = null;
            if (!_vaultSessionService.IsOpen)
                _screenOffSince = null;
        }

        private sealed class IdlePause(IdleLockService owner, DateTimeOffset startedAt) : IDisposable
        {
            public DateTimeOffset StartedAt { get; } = startedAt;

            public void Dispose() => owner.Release(this);
        }

        private sealed class PendingOpening(IdleLockService owner) : IPendingOpening
        {
            // Antes de o arquivo ser lido não se sabe o tempo escolhido: só a tela apagada conta.
            public VaultSettings Settings { get; private set; } = new() { AutoLockEnabled = false };

            public void StartIdleCount(VaultSettings settings)
            {
                if (!ReferenceEquals(owner._opening, this))
                    return;

                Settings = settings;
                owner._lastActivity = owner._timeProvider.GetUtcNow();
            }

            // Uma abertura que já não é a corrente não pode mais abrir.
            public LockReason? ExpiredReason =>
                ReferenceEquals(owner._opening, this) ? owner.DueReason() : LockReason.WindowRecreated;

            public void Discard(PickedFile file)
            {
                if (ExpiredReason is { } reason)
                    owner._notice = new LockNotice(reason, Settings.AutoLockMinutes, UserIsBack: false, file);
            }

            public void Dispose() => owner.EndOpening(this);
        }
    }
}
