using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // Agrupa o que o cofre aberto usa para falar com a pessoa e com o sistema - só para manter o
    // construtor de VaultViewModel dentro do limite de parâmetros do analisador estático.
    public sealed class VaultInteractions(
        IClipboardService clipboardService,
        IAlertService alertService,
        IAppLauncherService appLauncherService)
    {
        public IClipboardService ClipboardService { get; } = clipboardService;

        public IAlertService AlertService { get; } = alertService;

        public IAppLauncherService AppLauncherService { get; } = appLauncherService;
    }
}
