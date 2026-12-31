using Android.Views;
using GDSB.MAUI.Services;
using Microsoft.Maui.ApplicationModel;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // FLAG_SECURE: sem captura nem gravação de tela, e cartão em branco na lista de apps recentes.
    // Na abertura quem aplica é a MainActivity, antes do primeiro quadro.
    public class ScreenCaptureBlocker : IScreenCaptureBlocker
    {
        public bool IsSupported => true;

        public void Apply(bool block)
        {
            if (Platform.CurrentActivity?.Window is not { } window)
                return;

            if (block)
                window.AddFlags(WindowManagerFlags.Secure);
            else
                window.ClearFlags(WindowManagerFlags.Secure);
        }
    }
}
