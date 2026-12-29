using GDSB.Domain.Interfaces;
using GDSB.Infrastructure;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // ProfileFileService (Infrastructure) só enxerga uma "location" opaca. Aqui ela é normalmente
    // um content:// URI do Storage Access Framework, escolhido/criado pelo FilePickerService deste
    // projeto (ver lá o porquê).
    public class AndroidSafFileSystem : IVaultFileSystem
    {
        private const string ContentScheme = "content://";

        // Valor de DocumentsContract.Document.COLUMN_LAST_MODIFIED (milissegundos desde 1970).
        private const string LastModifiedColumn = "last_modified";

        // Cada arquivo aberto pelo app aparece aqui como um link para o caminho real.
        private const string OpenDescriptorsFolder = "/proc/self/fd/";

        private static readonly LocalFileSystem LocalFiles = new();

        // False faz o ProfileFileService gravar sem backup, então só sai daqui com prova de que não há
        // o que preservar. "Não deu para saber" é IOException, nunca false.
        public bool Exists(string location)
        {
            if (!IsContentUri(location))
                return LocalFiles.Exists(location);

            Exception cause;
            try
            {
                using var stream = OpenContentInputStream(location);
                if (stream is not null)
                    return true;

                cause = new FileNotFoundException($"Não foi possível abrir o cofre em {location}.");
            }
            catch (Exception ex)
            {
                cause = ex;
            }

            throw new IOException($"Não foi possível verificar o cofre em {location}.", cause);
        }

        // As exceções do lado Java (Java.IO.*, Java.Lang.SecurityException e afins) não derivam de
        // System.IO.IOException. Leitura e gravação convertem toda falha em IOException, com a causa
        // em InnerException, para o ViewModel distinguir "não deu para ler o arquivo" (nuvem fora do
        // ar, permissão revogada) de "senha errada".
        public byte[] ReadAllBytes(string location)
        {
            try
            {
                if (!IsContentUri(location))
                    return File.ReadAllBytes(location);

                using var stream = OpenContentInputStream(location)
                    ?? throw new FileNotFoundException($"Não foi possível abrir o cofre em {location}.");
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível ler o cofre em {location}.", ex);
            }
        }

        public byte[] ReadPrefix(string location, int maxBytes)
        {
            try
            {
                using var stream = IsContentUri(location)
                    ? OpenContentInputStream(location)
                        ?? throw new FileNotFoundException($"Não foi possível abrir o cofre em {location}.")
                    : File.OpenRead(location);

                return LocalFileSystem.ReadUpTo(stream, maxBytes);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível ler o cofre em {location}.", ex);
            }
        }

        public void WriteAllBytes(string location, byte[] data)
        {
            try
            {
                if (!IsContentUri(location))
                {
                    File.WriteAllBytes(location, data);
                    return;
                }

                var resolver = global::Android.App.Application.Context.ContentResolver
                    ?? throw new InvalidOperationException("ContentResolver indisponível.");
                var uri = global::Android.Net.Uri.Parse(location)
                    ?? throw new FileNotFoundException($"Não foi possível interpretar a localização do cofre: {location}.");

                // "wt" = write + truncate: sem isso, alguns provedores concatenam em vez de substituir.
                using var stream = resolver.OpenOutputStream(uri, "wt")
                    ?? throw new FileNotFoundException($"Não foi possível gravar o cofre em {location}.");
                stream.Write(data, 0, data.Length);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                // O try cobre também o fechamento do stream, que é onde alguns provedores de nuvem
                // só então acusam a falha.
                throw new IOException($"Não foi possível gravar o cofre em {location}.", ex);
            }
        }

        private static bool IsContentUri(string location) =>
            location.StartsWith(ContentScheme, StringComparison.Ordinal);

        // Tamanho ausente, nulo ou negativo é desconhecido (GetLong de uma coluna nula devolveria zero).
        // Alguns provedores não deixam ler o documento recém-criado pelo ACTION_CREATE_DOCUMENT antes da
        // primeira gravação, e é só para esse caso que o zero vale (ver IVaultFileSystem).
        public long? ReportedSize(string location)
        {
            if (!IsContentUri(location))
                return LocalFiles.ReportedSize(location);

            try
            {
                var sizeColumn = global::Android.Provider.IOpenableColumns.Size;
                var resolver = global::Android.App.Application.Context.ContentResolver;
                var uri = global::Android.Net.Uri.Parse(location);
                if (sizeColumn is null || uri is null)
                    return null;

                using var cursor = resolver?.Query(uri, new[] { sizeColumn }, null, null, null);
                if (cursor is null || !cursor.MoveToFirst())
                    return null;

                var columnIndex = cursor.GetColumnIndex(sizeColumn);
                if (columnIndex < 0 || cursor.IsNull(columnIndex))
                    return null;

                var size = cursor.GetLong(columnIndex);
                return size >= 0 ? size : null;
            }
            catch
            {
                // Consulta que falha não prova nada: quem chamou fica com a falha da abertura.
                return null;
            }
        }

        // Coluna ausente, nula ou zerada é "não se sabe": há provedor que não a informa.
        public DateTime? GetLastModifiedUtc(string location)
        {
            if (!IsContentUri(location))
                return LocalFiles.GetLastModifiedUtc(location);

            try
            {
                var resolver = global::Android.App.Application.Context.ContentResolver;
                var uri = global::Android.Net.Uri.Parse(location);
                if (uri is null)
                    return null;

                using var cursor = resolver?.Query(uri, new[] { LastModifiedColumn }, null, null, null);
                if (cursor is null || !cursor.MoveToFirst())
                    return null;

                var columnIndex = cursor.GetColumnIndex(LastModifiedColumn);
                if (columnIndex < 0 || cursor.IsNull(columnIndex))
                    return null;

                var milliseconds = cursor.GetLong(columnIndex);
                return milliseconds > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime : null;
            }
            catch
            {
                // Há provedor que recusa a coluna na consulta: a data é só informativa.
                return null;
            }
        }

        // O mesmo arquivo de Downloads tem um endereço quando é criado (raw:/storage/...) e outro quando é
        // escolhido (msf:123): só o arquivo que cada endereço abre diz se é o mesmo.
        public bool? IsSameFile(string first, string second)
        {
            try
            {
                if (string.Equals(first, second, StringComparison.Ordinal))
                    return true;

                if (!IsContentUri(first) && !IsContentUri(second))
                    return LocalFiles.IsSameFile(first, second);

                return SharedStoragePath.AreSame(
                    ResolveRealPath(first), ResolveRealPath(second), IsLocalFile(first) && IsLocalFile(second));
            }
            catch (Exception)
            {
                // Endereço que não abre não prova nada, nem que é o mesmo arquivo nem que é outro.
                return null;
            }
        }

        // Medido no Drive: entrega a última versão que baixou e só busca a nova depois de alguém ler.
        public bool MayServeStaleContent(string location) => !IsLocalFile(location);

        private static bool IsLocalFile(string location) =>
            !IsContentUri(location)
            || global::Android.Net.Uri.Parse(location)?.Authority
                is CopyDestinationDescriber.ExternalStorageAuthority
                or CopyDestinationDescriber.DownloadsAuthority
                or CopyDestinationDescriber.MediaAuthority;

        // Sempre "r": aqui o endereço pode ser o do próprio cofre, e abrir para gravar poderia truncá-lo.
        private static string? ResolveRealPath(string location)
        {
            if (!IsContentUri(location))
                return Path.GetFullPath(location);

            var resolver = global::Android.App.Application.Context.ContentResolver;
            var uri = global::Android.Net.Uri.Parse(location);
            if (uri is null)
                return null;

            using var descriptor = resolver?.OpenFileDescriptor(uri, "r");
            if (descriptor is null)
                return null;

            try
            {
                return global::Android.Systems.Os.Readlink($"{OpenDescriptorsFolder}{descriptor.Fd}");
            }
            finally
            {
                // O Dispose só solta a referência ao objeto Java: sem o Close, o arquivo do cofre
                // ficaria aberto até o coletor passar.
                descriptor.Close();
            }
        }

        // Uri.Parse devolve null se a location não for um URI válido: sem stream, quem chamou cai no
        // próprio tratamento de "não foi possível abrir".
        private static Stream? OpenContentInputStream(string location)
        {
            var resolver = global::Android.App.Application.Context.ContentResolver;
            var uri = global::Android.Net.Uri.Parse(location);
            if (uri is null)
                return null;

            return resolver?.OpenInputStream(uri);
        }
    }
}
