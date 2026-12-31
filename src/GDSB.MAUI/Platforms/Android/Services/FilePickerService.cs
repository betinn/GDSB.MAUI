using Android.App;
using Android.Content;
using GDSB.MAUI.Interfaces;
using Microsoft.Maui.ApplicationModel;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // Usa o Storage Access Framework (SAF) direto, em vez do FilePicker do MAUI Essentials: o
    // FilePicker copia o conteúdo escolhido para o cache do app e devolve o caminho dessa cópia,
    // nunca o arquivo original - qualquer gravação depois disso nunca chega no arquivo de verdade,
    // o que quebra o uso com pastas sincronizadas (Google Drive, OneDrive). Com SAF, guardamos o
    // content:// URI com permissão persistente e lemos/gravamos nele direto via ContentResolver
    // (ver AndroidSafFileSystem) - inclusive quando o provedor por trás é um app de sync, que
    // então cuida de subir a mudança sozinho.
    public class FilePickerService : IFilePickerService
    {
        private const int RequestOpenDocument = 41001;
        private const int RequestCreateDocument = 41002;
        private const string GdsbMimeType = "application/octet-stream";

        public async Task<PickedFile?> PickFileNameAsync()
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            // Sem filtro de tipo: o rótulo MIME de um .GDSBX depende do provedor que o guarda (o
            // Google Drive já rotulou um cofre válido como video/mp2t), e um filtro por
            // application/octet-stream o esconderia do seletor. Quem decide se o arquivo serve é o
            // conteúdo (cabeçalho GDSB / formato v1), lido ao abrir o cofre.
            intent.SetType("*/*");
            var location = await LaunchAndAwaitAsync(intent, RequestOpenDocument);

            // Uri.Parse devolve null quando a location não é um URI válido - mesmo tratamento do
            // "não escolheu nada".
            if (string.IsNullOrEmpty(location) || global::Android.Net.Uri.Parse(location) is not { } uri)
                return null;

            return SafDocument.Describe(global::Android.App.Application.Context, uri);
        }

        public Task<string> PickSaveLocationAsync(string suggestedName)
        {
            var intent = new Intent(Intent.ActionCreateDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType(GdsbMimeType);
            intent.PutExtra(Intent.ExtraTitle, suggestedName);
            return LaunchAndAwaitAsync(intent, RequestCreateDocument);
        }

        private static Task<string> LaunchAndAwaitAsync(Intent intent, int requestCode)
        {
            var tcs = new TaskCompletionSource<string>();
            var activity = Platform.CurrentActivity;

            // Cadeia vazia é o "não escolheu nada" que os chamadores já tratam com
            // string.IsNullOrEmpty (PickFileNameAsync aqui e os ViewModels do outro lado).
            if (activity is null)
            {
                tcs.SetResult(string.Empty);
                return tcs.Task;
            }

            MainActivity.RegisterDocumentPickCallback(requestCode, (resultCode, data) =>
            {
                var uri = resultCode == Result.Ok ? data?.Data : null;
                if (data is null || uri is null)
                {
                    tcs.TrySetResult(string.Empty);
                    return;
                }

                SafDocument.TryTakePersistablePermission(activity.ContentResolver, uri, data.Flags);

                // Uri.ToString() é anulável no binding (herda de Object.toString): sem texto não
                // há location para devolver, e cadeia vazia é o mesmo "não escolheu nada" tratado
                // acima, que os chamadores já leem com string.IsNullOrEmpty.
                tcs.TrySetResult(uri.ToString() ?? string.Empty);
            });

            activity.StartActivityForResult(intent, requestCode);
            return tcs.Task;
        }
    }
}
