using GDSB.MAUI.Services;
using Windows.ApplicationModel.DataTransfer;
using DataPackage = Windows.ApplicationModel.DataTransfer.DataPackage;
using SystemClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace GDSB.MAUI.Platforms.Windows.Services
{
    public class PlatformClipboard : IPlatformClipboard
    {
        public Task SetTextAsync(string text, bool sensitive)
        {
            var package = new DataPackage();
            package.SetText(text);

            if (!sensitive)
            {
                SystemClipboard.SetContent(package);
            }
            else if (!SystemClipboard.SetContentWithOptions(
                package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
            {
                // Nunca cair para a cópia comum, que entraria no histórico.
                throw new InvalidOperationException("A área de transferência recusou a cópia.");
            }

            // Sem Flush, de propósito: ele deixaria a senha colável depois de fechar o app, quando a
            // limpeza automática já não roda.
            return Task.CompletedTask;
        }

        public async Task<string?> GetTextAsync()
        {
            var content = SystemClipboard.GetContent();
            return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : string.Empty;
        }

        // Clear, e não um texto vazio: não deixa entrada no histórico.
        public Task ClearAsync()
        {
            SystemClipboard.Clear();
            return Task.CompletedTask;
        }
    }
}
