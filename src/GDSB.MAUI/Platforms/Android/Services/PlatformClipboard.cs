using Android.Content;
using Android.OS;
using GDSB.MAUI.Services;
using Microsoft.Maui.ApplicationModel;

namespace GDSB.MAUI.Platforms.Android.Services
{
    public class PlatformClipboard : IPlatformClipboard
    {
        // O valor de ClipDescription.EXTRA_IS_SENSITIVE (API 33); antes dela, teclados já liam a
        // mesma chave.
        private const string SensitiveExtra = "android.content.extra.IS_SENSITIVE";

        private static readonly TimeSpan FocusTimeout = TimeSpan.FromSeconds(2);

        public Task SetTextAsync(string text, bool sensitive)
        {
            var clip = ClipData.NewPlainText("GDSB", text);

            if (sensitive && OperatingSystem.IsAndroidVersionAtLeast(24) && clip?.Description is { } description)
            {
                var extras = new PersistableBundle();
                extras.PutBoolean(SensitiveExtra, true);
                description.Extras = extras;
            }

            GetManager().PrimaryClip = clip;
            return Task.CompletedTask;
        }

        // Do Android 10 em diante a leitura vem vazia sem foco, e na volta ao app o foco chega
        // depois do OnResume: daí a espera curta antes de concluir que não dá para ler.
        public async Task<string?> GetTextAsync()
        {
            var manager = GetManager();
            if (manager.PrimaryClip is { } clip)
                return TextOf(clip);

            if (Platform.CurrentActivity is not { } activity)
                return null;

            if (!activity.HasWindowFocus)
            {
                await WindowFocus.WaitAsync(activity, FocusTimeout);
                if (manager.PrimaryClip is { } focused)
                    return TextOf(focused);
            }

            return activity.HasWindowFocus ? string.Empty : null;
        }

        public Task ClearAsync()
        {
            var manager = GetManager();

            // O teclado da Samsung ignora IS_SENSITIVE e continua sugerindo a senha depois do
            // ClearPrimaryClip, e também depois de um texto vazio: só outro texto a tira de lá.
            manager.PrimaryClip = ClipData.NewPlainText("GDSB", " ");

            if (OperatingSystem.IsAndroidVersionAtLeast(28))
                manager.ClearPrimaryClip();
            else
                manager.PrimaryClip = ClipData.NewPlainText(string.Empty, string.Empty);

            return Task.CompletedTask;
        }

        // Vazio, e não null, para o que não é texto: outra coisa copiada não se apaga.
        private static string TextOf(ClipData clip) =>
            clip.ItemCount > 0 ? clip.GetItemAt(0)?.Text ?? string.Empty : string.Empty;

        private static ClipboardManager GetManager() =>
            global::Android.App.Application.Context.GetSystemService(Context.ClipboardService) as ClipboardManager
            ?? throw new InvalidOperationException("ClipboardManager indisponível.");
    }
}
