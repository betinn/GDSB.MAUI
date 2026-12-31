namespace GDSB.MAUI.Services
{
    // A limpeza não depende do cofre continuar aberto: bloquear não a cancela.
    public sealed class ClipboardService : IClipboardService, IDisposable
    {
        private const int MaxQuickRetries = 5;

        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

        private readonly IPlatformClipboard _clipboard;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly TimeProvider _timeProvider;
        private readonly ITimer _timer;

        private PendingClear? _pending;

        public ClipboardService(
            IPlatformClipboard clipboard,
            IVaultSessionService vaultSessionService,
            IUiDispatcher uiDispatcher,
            TimeProvider timeProvider)
        {
            _clipboard = clipboard;
            _vaultSessionService = vaultSessionService;
            _timeProvider = timeProvider;
            _timer = timeProvider.CreateTimer(
                _ => uiDispatcher.Post(ClearIfDueAsync), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public async Task SetTextAsync(string text, bool sensitive = false)
        {
            await _clipboard.SetTextAsync(text, sensitive);

            var settings = _vaultSessionService.Settings;
            if (!settings.ClipboardClearEnabled)
            {
                Forget();
                return;
            }

            var now = _timeProvider.GetUtcNow();
            var wait = TimeSpan.FromSeconds(settings.ClipboardClearSeconds);
            _pending = new PendingClear(text, now, now + wait);
            _timer.Change(wait, Timeout.InfiniteTimeSpan);
        }

        public Task OnResumeAsync() => ClearIfDueAsync();

        public void Dispose() => _timer.Dispose();

        private async Task ClearIfDueAsync()
        {
            if (_pending is not { } pending)
                return;

            var now = _timeProvider.GetUtcNow();
            if (now >= pending.CopiedAt && now < pending.DueAt)
            {
                // O temporizador do sistema pode disparar um pouco antes da hora.
                _timer.Change(pending.DueAt - now, Timeout.InfiniteTimeSpan);
                return;
            }

            string? current;
            try
            {
                current = await _clipboard.GetTextAsync();
            }
            catch (Exception)
            {
                current = null;
            }

            // Uma cópia nova durante a leitura tem o próprio prazo.
            if (!ReferenceEquals(_pending, pending))
                return;

            // Sem conseguir ler, limpa assim mesmo: o aviso de cópia prometeu.
            if (current is null || current == pending.Text)
            {
                try
                {
                    await _clipboard.ClearAsync();
                }
                catch (Exception)
                {
                    // Outro programa pode estar com a área de transferência aberta no instante:
                    // insiste um pouco, e depois disso continua pendente para a próxima volta ao app.
                    if (ReferenceEquals(_pending, pending) && pending.FailedClears++ < MaxQuickRetries)
                        _timer.Change(RetryDelay, Timeout.InfiniteTimeSpan);

                    return;
                }
            }

            if (ReferenceEquals(_pending, pending))
                Forget();
        }

        private void Forget()
        {
            _pending = null;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private sealed class PendingClear(string text, DateTimeOffset copiedAt, DateTimeOffset dueAt)
        {
            public int FailedClears { get; set; }

            public string Text { get; } = text;

            public DateTimeOffset CopiedAt { get; } = copiedAt;

            public DateTimeOffset DueAt { get; } = dueAt;
        }
    }
}
