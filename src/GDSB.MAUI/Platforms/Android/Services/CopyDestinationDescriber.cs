using Android.Content;
using Android.Content.PM;
using Android.OS.Storage;
using Android.Provider;
using GDSB.MAUI.Services;
using AndroidUri = Android.Net.Uri;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // Diz para onde a cópia foi, pelo provedor do Storage Access Framework que atende a Uri.
    public sealed class CopyDestinationDescriber : ICopyDestinationDescriber
    {
        internal const string ExternalStorageAuthority = "com.android.externalstorage.documents";
        internal const string DownloadsAuthority = "com.android.providers.downloads.documents";
        internal const string MediaAuthority = "com.android.providers.media.documents";

        public CopyDestination Describe(string location)
        {
            string? fileName = null;
            try
            {
                var context = global::Android.App.Application.Context;
                var uri = AndroidUri.Parse(location);
                if (uri is null || uri.Scheme != ContentResolver.SchemeContent)
                    return new(string.Empty, null, Path.IsPathFullyQualified(location) ? Path.GetFileName(location) : null);

                fileName = QueryDisplayName(context.ContentResolver, uri);
                var (label, isOffDevice) = Classify(context, uri);
                return new(label, isOffDevice, fileName);
            }
            catch (Exception)
            {
                // A cópia já está gravada e conferida: sem resposta, só não se afirma onde ela ficou.
                return new(string.Empty, null, fileName);
            }
        }

        private static (string Label, bool? IsOffDevice) Classify(Context context, AndroidUri uri)
        {
            var authority = uri.Authority ?? string.Empty;

            if (authority.StartsWith("com.google.android.apps.docs.storage", StringComparison.Ordinal))
                return ("Google Drive", true);

            if (authority.StartsWith("com.microsoft.skydrive.", StringComparison.Ordinal))
                return ("OneDrive", true);

            if (authority.StartsWith("com.dropbox.", StringComparison.Ordinal))
                return ("Dropbox", true);

            return authority switch
            {
                ExternalStorageAuthority => ClassifyExternalStorage(context, uri),
                DownloadsAuthority or MediaAuthority => (string.Empty, false),
                _ => (ApplicationLabel(context, authority), null),
            };
        }

        // O id do documento é "raiz:caminho". Cartão SD e pendrive saem do aparelho, mas podem ficar
        // nele para sempre: não se afirma nem uma coisa nem outra.
        private static (string Label, bool? IsOffDevice) ClassifyExternalStorage(Context context, AndroidUri uri)
        {
            var documentId = DocumentsContract.GetDocumentId(uri) ?? string.Empty;
            var separator = documentId.IndexOf(':');
            if (separator <= 0)
                return (string.Empty, null);

            // "home" é o atalho para Documentos, no mesmo armazenamento de "primary".
            var root = documentId[..separator];
            return root is "primary" or "home"
                ? (string.Empty, false)
                : (VolumeTitle(context, root), null);
        }

        private static string VolumeTitle(Context context, string root)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(24)
                || context.GetSystemService(Context.StorageService) is not StorageManager storage)
                return string.Empty;

            // Laço em vez de LINQ: dentro de uma lambda o analisador não vê a guarda de versão.
            foreach (var volume in storage.StorageVolumes)
            {
                if (string.Equals(volume.Uuid, root, StringComparison.OrdinalIgnoreCase))
                    return volume.GetDescription(context) ?? string.Empty;
            }

            return string.Empty;
        }

        private static string ApplicationLabel(Context context, string authority)
        {
            var packageManager = context.PackageManager;
            if (packageManager is null)
                return string.Empty;

            var provider = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? packageManager.ResolveContentProvider(authority, PackageManager.ComponentInfoFlags.Of(0))
                : packageManager.ResolveContentProvider(authority, (PackageInfoFlags)0);

            return provider?.ApplicationInfo?.LoadLabel(packageManager) ?? string.Empty;
        }

        private static string? QueryDisplayName(ContentResolver? resolver, AndroidUri uri)
        {
            try
            {
                var column = IOpenableColumns.DisplayName;
                if (column is null)
                    return null;

                using var cursor = resolver?.Query(uri, new[] { column }, null, null, null);
                if (cursor is null || !cursor.MoveToFirst())
                    return null;

                var index = cursor.GetColumnIndex(column);
                return index >= 0 ? cursor.GetString(index) : null;
            }
            catch (Exception)
            {
                // Sem o nome de exibição o lugar ainda pode ser dito.
                return null;
            }
        }
    }
}
