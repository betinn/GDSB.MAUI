using Android.Content;
using Android.Content.PM;
using Android.Provider;
using GDSB.MAUI.Interfaces;
using AndroidUri = Android.Net.Uri;

namespace GDSB.MAUI.Platforms.Android
{
    // O que se pergunta ao Android sobre um documento recebido, seja pelo seletor
    // (FilePickerService) ou por "Abrir com" (IncomingVaultIntent).
    internal static class SafDocument
    {
        // Só exibição: nada é decidido por este nome.
        private const string FallbackDisplayName = "cofre.GDSBX";

        private static readonly TimeSpan DisplayNameTimeout = TimeSpan.FromMilliseconds(1500);

        public static PickedFile? Describe(Context context, AndroidUri uri)
        {
            // Um file:// vira caminho comum: o AndroidSafFileSystem só trata content:// como URI.
            var isFile = uri.Scheme == ContentResolver.SchemeFile;
            var location = isFile ? uri.Path : uri.ToString();
            if (string.IsNullOrEmpty(location))
                return null;

            if (isFile)
            {
                using var file = new Java.IO.File(location);
                return new PickedFile(location, FallbackName(uri), file.CanWrite(), file.CanRead());
            }

            var canWrite = context.CheckCallingOrSelfUriPermission(uri, ActivityFlags.GrantWriteUriPermission) == Permission.Granted;
            var displayName = QueryDisplayNameWithTimeout(context.ContentResolver, uri) ?? FallbackName(uri);

            return new PickedFile(location, displayName, canWrite, IsPersisted(context.ContentResolver, uri, canWrite));
        }

        public static void TryTakePersistablePermission(ContentResolver? resolver, AndroidUri uri, ActivityFlags grantedFlags)
        {
            try
            {
                var takeFlags = grantedFlags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
                resolver?.TakePersistableUriPermission(uri, takeFlags);
            }
            catch
            {
                // Alguns provedores (ou versões antigas do Android) não suportam permissão
                // persistente - a leitura/gravação ainda funciona normalmente nesta sessão.
            }
        }

        // Confere a lista do sistema em vez de confiar que o Take não lançou. Um arquivo gravável
        // agora, mas persistido só para leitura, não conta: amanhã a gravação falharia.
        private static bool IsPersisted(ContentResolver? resolver, AndroidUri uri, bool needsWrite) =>
            resolver?.PersistedUriPermissions.Any(permission =>
                uri.Equals(permission.Uri)
                && permission.IsReadPermission
                && (!needsWrite || permission.IsWritePermission)) ?? false;

        // Quem chama está na thread de UI (no "Abrir com", dentro do OnCreate/OnNewIntent) e precisa
        // da resposta antes de seguir, para o arquivo já estar na caixa quando a tela inicial
        // consultar. A consulta vai ao provedor, que na nuvem pode demorar: roda fora daqui, com
        // espera limitada, e estourado o prazo vale o nome de reserva.
        private static string? QueryDisplayNameWithTimeout(ContentResolver? resolver, AndroidUri uri)
        {
            var query = Task.Run(() => QueryDisplayName(resolver, uri));
            return query.Wait(DisplayNameTimeout) ? query.Result : null;
        }

        // IOpenableColumns.DisplayName é o nome "de exibição" do documento, que pode não ter
        // relação nenhuma com o último segmento do content:// URI (provedores como o Google Drive
        // usam IDs opacos ali) - sem essa query não dá pra mostrar o nome escolhido na tela nem
        // reconhecer que o arquivo é um backup.
        private static string? QueryDisplayName(ContentResolver? resolver, AndroidUri uri)
        {
            try
            {
                // A classe OpenableColumns foi depreciada no binding do Android em favor da
                // interface IOpenableColumns. O nome da coluna é anulável ali, e sem ele não há
                // projeção para consultar.
                var displayNameColumn = IOpenableColumns.DisplayName;

                using var cursor = displayNameColumn is null
                    ? null
                    : resolver?.Query(uri, new[] { displayNameColumn }, null, null, null);
                if (cursor is not null && cursor.MoveToFirst())
                {
                    var columnIndex = cursor.GetColumnIndex(displayNameColumn);
                    if (columnIndex >= 0)
                    {
                        var name = cursor.GetString(columnIndex);
                        if (!string.IsNullOrEmpty(name))
                            return name;
                    }
                }
            }
            catch
            {
                // Cai pro fallback - vale mais mostrar algo do que quebrar o fluxo de abrir o cofre
                // por causa de um nome de exibição que não veio.
            }

            return null;
        }

        // LastPathSegment já vem decodificado, e num documento do armazenamento ele é do tipo
        // "primary:Download/cofre.GDSBX". Se o que sobrar não tiver cara de nome de arquivo (um id
        // opaco de nuvem, por exemplo), mostra um nome genérico em vez do id.
        private static string FallbackName(AndroidUri uri)
        {
            var segment = uri.LastPathSegment ?? string.Empty;
            var name = segment[(segment.LastIndexOfAny(['/', ':']) + 1)..];
            var extension = Path.GetExtension(name);

            return extension.Length is > 1 and <= 8 && name.Length <= 100 && !name.Contains('=')
                ? name
                : FallbackDisplayName;
        }
    }
}
