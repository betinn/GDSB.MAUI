namespace GDSB.MAUI.Services
{
    public class ClipboardService : IClipboardService
    {
        private const int ClearAttempts = 5;

        private static readonly TimeSpan ClearRetryDelay = TimeSpan.FromSeconds(1);

        private readonly IVaultSessionService _vaultSessionService;

        private CancellationTokenSource? _pendingClear;

        public ClipboardService(IVaultSessionService vaultSessionService)
        {
            _vaultSessionService = vaultSessionService;
        }

        public async Task SetTextAsync(string text)
        {
            if (_pendingClear is not null)
                await _pendingClear.CancelAsync();

            await Clipboard.SetTextAsync(text);

            var settings = _vaultSessionService.Settings;
            if (!settings.ClipboardClearEnabled)
                return;

            var cts = new CancellationTokenSource();
            _pendingClear = cts;
            ScheduleClear(text, TimeSpan.FromSeconds(settings.ClipboardClearSeconds), cts.Token);
        }

        // Dispara sem esperar - SetTextAsync não deve ficar pendurada pra retornar. Outra coisa copiada
        // nesse meio-tempo não é apagada, sempre que der para ler o que está lá.
        private static void ScheduleClear(string copiedText, TimeSpan clearAfter, CancellationToken token) =>
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(clearAfter, token);
                }
                catch (TaskCanceledException)
                {
                    return;
                }

                if (token.IsCancellationRequested)
                    return;

                // Na thread de tela: no Windows a área de transferência só atende a partir dela, e fora
                // dela a chamada falhava em silêncio e a senha copiada nunca era apagada.
                // Outro programa pode estar com a área de transferência aberta no instante: insiste um pouco.
                for (var attempt = 1; attempt <= ClearAttempts && !token.IsCancellationRequested; attempt++)
                {
                    try
                    {
                        await MainThread.InvokeOnMainThreadAsync(() => ClearIfUnchangedAsync(copiedText));
                        return;
                    }
                    catch (Exception) when (attempt < ClearAttempts)
                    {
                        await Task.Delay(ClearRetryDelay, CancellationToken.None);
                    }
                }
            }, CancellationToken.None);

        // No Android 10+ um app em segundo plano não consegue ler a área de transferência, só
        // escrever nela - e colar em outro app é o uso normal. O aviso prometeu a limpeza, então
        // sem conseguir ler ela acontece mesmo assim, ainda que leve algo copiado depois da senha.
        private static async Task ClearIfUnchangedAsync(string copiedText)
        {
            var current = await Clipboard.GetTextAsync();
            if (current == copiedText || (current is null && !CanReadClipboard))
                await Clipboard.SetTextAsync(string.Empty);
        }

#if ANDROID
        private static bool CanReadClipboard => Platform.CurrentActivity?.HasWindowFocus == true;
#else
        private static bool CanReadClipboard => true;
#endif
    }
}
