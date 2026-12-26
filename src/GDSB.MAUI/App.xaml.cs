using GDSB.MAUI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace GDSB.MAUI
{
    public partial class App : Application
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IIdleLockService _idleLockService;
        private readonly IClipboardService _clipboardService;
        private readonly IScreenProtectionService _screenProtectionService;

        public App(
            IServiceProvider serviceProvider,
            IIdleLockService idleLockService,
            IClipboardService clipboardService,
            IScreenProtectionService screenProtectionService)
        {
            InitializeComponent();
            _serviceProvider = serviceProvider;
            _idleLockService = idleLockService;
            _clipboardService = clipboardService;
            _screenProtectionService = screenProtectionService;
        }

        // A raiz da janela é a AppShell resolvida do container (registrada como transiente em
        // MauiProgram), e não uma atribuição a MainPage - que o MAUI 10 depreciou. CreateWindow
        // roda depois do construtor da App, ou seja, ainda mais tarde que o ponto onde MauiProgram
        // aplica a cultura salva: quando o primeiro XAML é lido, o catálogo já está na cultura
        // certa. Devolvemos a Window pronta em vez de chamar base.CreateWindow, porque a
        // implementação da base só sabe criar janela a partir do MainPage obsoleto.
        protected override Window CreateWindow(IActivationState? activationState)
        {
            // O Android recria a Activity com o processo vivo, e a janela é sempre outra. Antes de montar
            // a tela, e não no evento Created: a UnlockPage aparece antes dele, e precisa já achar a
            // sessão antiga encerrada e o rascunho guardado.
            _ = _idleLockService.OnWindowCreatedAsync();

            var shell = _serviceProvider.GetRequiredService<AppShell>();
            var window = new Window(shell);
            window.Created += (_, _) =>
            {
                _screenProtectionService.Apply();
#if WINDOWS
                Platforms.Windows.LockTriggers.Attach(window, _idleLockService);
#endif
            };

            // Resumed não vem em toda volta: no Android ele só sai no onRestart.
            window.Activated += async (_, _) => await _idleLockService.OnResumeAsync();
            return window;
        }

        protected override void OnSleep()
        {
            // O Android não navega com o app em segundo plano, e o bloqueio espera a volta. No Windows a
            // janela pode reaparecer sem ser ativada (Win+D): o cofre precisa fechar mesmo minimizado.
            if (!OperatingSystem.IsWindows())
                _idleLockService.OnSleep();
        }

        protected override async void OnResume()
        {
            await _idleLockService.OnResumeAsync();
            await _clipboardService.OnResumeAsync();
        }
    }
}
