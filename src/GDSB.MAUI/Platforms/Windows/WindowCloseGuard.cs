using Microsoft.UI.Windowing;

namespace GDSB.MAUI.Platforms.Windows
{
    // Segura o fechamento da janela (X, Alt+F4, barra de tarefas) enquanto a tela não deixar.
    public sealed class WindowCloseGuard : IDisposable
    {
        private readonly AppWindow _appWindow;
        private readonly Func<bool> _canClose;

        private WindowCloseGuard(AppWindow appWindow, Func<bool> canClose)
        {
            _appWindow = appWindow;
            _canClose = canClose;
            _appWindow.Closing += OnClosing;
        }

        public static WindowCloseGuard? Attach(Microsoft.Maui.Controls.Window? window, Func<bool> canClose) =>
            window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window platformWindow
                ? new WindowCloseGuard(platformWindow.AppWindow, canClose)
                : null;

        public void Dispose() => _appWindow.Closing -= OnClosing;

        private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_canClose())
                return;

            args.Cancel = true;

            // Fechada pela barra de tarefas com a janela minimizada, a pergunta ficaria escondida.
            if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
        }
    }
}
