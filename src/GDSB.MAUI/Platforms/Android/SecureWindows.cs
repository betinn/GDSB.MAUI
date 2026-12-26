using Android.App;
using Android.Views;
using Android.Views.Inspectors;

namespace GDSB.MAUI.Platforms.Android
{
    // O FLAG_SECURE vale por janela, e os diálogos (alerta, lista do Picker) abrem a própria.
    internal static class SecureWindows
    {
        // Chamado quando a Activity perde o foco, que é o que acontece quando um diálogo abre.
        // Antes da API 29 não há como enumerar as janelas: só a da Activity fica protegida.
        public static void FollowActivity(Activity activity)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(29)
                || activity.Window?.DecorView is not { } decor
                || activity.Window.Attributes is not { } attributes
                || !attributes.Flags.HasFlag(WindowManagerFlags.Secure))
                return;

            decor.Post(() =>
            {
                // Repetida aqui porque a análise de plataforma não atravessa a lambda.
                if (!OperatingSystem.IsAndroidVersionAtLeast(29))
                    return;

                foreach (var view in WindowInspector.GlobalWindowViews)
                {
                    if (view.LayoutParameters is not WindowManagerLayoutParams layout
                        || layout.Flags.HasFlag(WindowManagerFlags.Secure))
                        continue;

                    layout.Flags |= WindowManagerFlags.Secure;
                    activity.WindowManager?.UpdateViewLayout(view, layout);
                }
            });
        }
    }
}
