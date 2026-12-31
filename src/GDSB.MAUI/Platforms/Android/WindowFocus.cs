using Android.App;

namespace GDSB.MAUI.Platforms.Android
{
    internal static class WindowFocus
    {
        // Se a janela já está em foco (o caso comum), retorna na hora. Senão espera o próximo
        // MainActivity.WindowFocusChanged(true), com teto para nunca travar: quem chama segue sem a
        // garantia de foco.
        public static Task WaitAsync(Activity activity, TimeSpan timeout)
        {
            if (activity.HasWindowFocus)
                return Task.CompletedTask;

            var tcs = new TaskCompletionSource();
            Action<bool>? handler = null;
            handler = hasFocus =>
            {
                if (!hasFocus)
                    return;

                MainActivity.WindowFocusChanged -= handler;
                tcs.TrySetResult();
            };
            MainActivity.WindowFocusChanged += handler;

            return Task.WhenAny(tcs.Task, Task.Delay(timeout))
                .ContinueWith(_ => MainActivity.WindowFocusChanged -= handler, TaskScheduler.Default);
        }
    }
}
